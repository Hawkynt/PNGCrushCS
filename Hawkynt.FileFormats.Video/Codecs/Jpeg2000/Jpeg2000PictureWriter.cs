using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs.Jpeg2000;

/// <summary>Turns a <see cref="RawImage"/> into component planes at its own depth and sub-sampling, and describes them in a JP2 header.</summary>
internal static class Jpeg2000PictureWriter {

  /// <summary>The planes to code, whether they are RGB and take the reversible colour transform, and the colour spaces to state.</summary>
  internal readonly record struct Picture(Jpeg2000Planes Planes, bool IsRgb, uint[] ColourSpaces);

  internal static Picture FromRawImage(RawImage frame) {
    if (frame.IsPlanarYuv)
      return _LumaChroma(frame);

    frame = frame.Format switch {
      PixelFormat.Gray8 or PixelFormat.Gray10 or PixelFormat.Gray16 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
        or PixelFormat.Rgb24 or PixelFormat.Rgb48 or PixelFormat.Rgba32 or PixelFormat.Rgba64 => frame,
      PixelFormat.Bgr24 or PixelFormat.Rgb565 => FastRawImageConverter.Convert(frame, PixelFormat.Rgb24),
      PixelFormat.Bgra32 or PixelFormat.Argb32 => FastRawImageConverter.Convert(frame, PixelFormat.Rgba32),
      _ when frame.IsIndexed => FastRawImageConverter.Convert(frame, frame.AlphaTable == null ? PixelFormat.Rgb24 : PixelFormat.Rgba32),
      _ => throw new NotSupportedException($"JPEG 2000 video is not written from {frame.Format} pictures; convert them to RGB or grey first."),
    };

    var (channels, depth) = frame.Format switch {
      PixelFormat.Gray8 => (1, 8),
      PixelFormat.Gray10 => (1, 10),
      PixelFormat.Gray16 => (1, 16),
      PixelFormat.GrayAlpha16 => (2, 8),
      PixelFormat.GrayAlpha32 => (2, 16),
      PixelFormat.Rgb24 => (3, 8),
      PixelFormat.Rgb48 => (3, 16),
      PixelFormat.Rgba32 => (4, 8),
      _ => (4, 16),
    };

    var count = frame.Width * frame.Height;
    var planes = new Jpeg2000Plane[channels];
    for (var c = 0; c < channels; ++c) {
      var samples = new int[count];
      for (var i = 0; i < count; ++i) {
        var at = i * channels + c;
        samples[i] = depth switch {
          8 => frame.PixelData[at],
          10 => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(2 * at)) & 0x3FF,
          _ => BinaryPrimitives.ReadUInt16BigEndian(frame.PixelData.AsSpan(2 * at)),
        };
      }

      planes[c] = new(frame.Width, frame.Height, depth, 1, 1, samples);
    }

    return new(new(frame.Width, frame.Height, planes), channels >= 3, [channels >= 3 ? Jpeg2000PictureHeader.SRGB : Jpeg2000PictureHeader.GREY]);
  }

  private static Picture _LumaChroma(RawImage frame) {
    var depth = RawImage.YuvBitDepth(frame.Format);
    var (dx, dy) = RawImage.YuvSubsampling(frame.Format);
    var planes = new Jpeg2000Plane[3];
    for (var c = 0; c < 3; ++c) {
      var (width, height) = frame.GetPlaneDimensions(c);
      var data = frame.GetPlaneData(c);
      var samples = new int[width * height];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = depth == 8 ? data[i] : Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data[(2 * i)..]), (1 << depth) - 1);
      planes[c] = new(width, height, depth, c == 0 ? 1 : dx, c == 0 ? 1 : dy, samples);
    }

    // sYCC, the only YCbCr of a plain JP2 reader, is full range. Limited range is stated beside it with a higher
    // precedence, in the numbers of T.801 Table M.25, for readers that know them. sYCC stands on both sides of it
    // because JP2 readers, OpenJPEG among them, take the first specification and FFmpeg takes the last.
    var bt709 = frame.ColorInfo?.Matrix is { } matrix and not RawMatrixCoefficients.Unspecified
      ? matrix == RawMatrixCoefficients.Bt709
      : frame.Width >= 720 || frame.Height >= 576;
    uint[] spaces = frame.ColorInfo?.Range == RawColorRange.Full
      ? [Jpeg2000PictureHeader.SYCC]
      : [Jpeg2000PictureHeader.SYCC, bt709 ? Jpeg2000PictureHeader.BT709_LIMITED : Jpeg2000PictureHeader.BT601_LIMITED, Jpeg2000PictureHeader.SYCC];
    return new(new(frame.Width, frame.Height, planes), false, spaces);
  }

  /// <summary>Takes every second row of every component, from row <paramref name="first"/> on.</summary>
  internal static Jpeg2000Planes Field(Jpeg2000Planes picture, int first) {
    var planes = Array.ConvertAll(picture.Planes, plane => {
      if (plane.Height % 2 != 0)
        throw new NotSupportedException("Field-coded JPEG 2000 needs an even number of rows in every component.");

      var samples = new int[plane.Samples.Length / 2];
      for (var y = 0; y < plane.Height / 2; ++y)
        Array.Copy(plane.Samples, (2 * y + first) * plane.Width, samples, y * plane.Width, plane.Width);
      return plane with { Height = plane.Height / 2, Samples = samples };
    });
    return new(picture.Width, picture.Height / 2, planes);
  }

  /// <summary>A JP2 file (ISO/IEC 15444-1 Annex I) around the codestreams of one picture.</summary>
  internal static byte[] ToJp2(Picture picture, int height, params byte[][] codestreams) {
    using var output = new MemoryStream();
    output.Write(Jp2Box.JP2_SIGNATURE_BYTES);
    Jp2Box.WriteBox(output, Jp2Box.TYPE_FILE_TYPE, [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8]);
    Jp2Box.WriteBox(output, Jp2Box.TYPE_JP2_HEADER, _Header(picture, height));
    foreach (var codestream in codestreams)
      Jp2Box.WriteBox(output, Jp2Box.TYPE_CODESTREAM, codestream);
    return output.ToArray();
  }

  private static byte[] _Header(Picture picture, int height) {
    var planes = picture.Planes.Planes;
    using var output = new MemoryStream();
    var ihdr = new byte[14];
    BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)height);
    BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)picture.Planes.Width);
    BinaryPrimitives.WriteUInt16BigEndian(ihdr.AsSpan(8), (ushort)planes.Length);
    ihdr[10] = (byte)(planes[0].Precision - 1);
    ihdr[11] = 7;
    Jp2Box.WriteBox(output, Jp2Box.TYPE_IMAGE_HEADER, ihdr);

    foreach (var space in picture.ColourSpaces) {
      var colr = new byte[7];
      colr[0] = 1;
      colr[1] = (byte)(space is Jpeg2000PictureHeader.BT709_LIMITED or Jpeg2000PictureHeader.BT601_LIMITED ? 1 : 0);
      BinaryPrimitives.WriteUInt32BigEndian(colr.AsSpan(3), space);
      Jp2Box.WriteBox(output, Jp2Box.TYPE_COLOUR_SPEC, colr);
    }

    if (planes.Length is not (2 or 4))
      return output.ToArray();

    var cdef = new byte[2 + 6 * planes.Length];
    BinaryPrimitives.WriteUInt16BigEndian(cdef, (ushort)planes.Length);
    for (var c = 0; c < planes.Length; ++c) {
      var opacity = c == planes.Length - 1;
      BinaryPrimitives.WriteUInt16BigEndian(cdef.AsSpan(2 + 6 * c), (ushort)c);
      BinaryPrimitives.WriteUInt16BigEndian(cdef.AsSpan(4 + 6 * c), (ushort)(opacity ? 1 : 0));
      BinaryPrimitives.WriteUInt16BigEndian(cdef.AsSpan(6 + 6 * c), (ushort)(opacity ? 0 : c + 1));
    }

    Jp2Box.WriteBox(output, Jp2Box.TypeFromString("cdef"), cdef);
    return output.ToArray();
  }
}
