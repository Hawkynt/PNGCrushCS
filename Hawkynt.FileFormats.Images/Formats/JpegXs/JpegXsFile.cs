using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>A JPEG XS picture (ISO/IEC 21122): a <c>.jxs</c> file or a bare codestream.</summary>
/// <remarks>Samples are held as the codestream has them, a plane for every component. See SPEC.md.</remarks>
[FormatMagicBytes([0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x53, 0x20, 0x0D, 0x0A, 0x87, 0x0A])]
[FormatMagicBytes([0xFF, 0x10, 0xFF, 0x50])]
[FormatMimeType("image/jxs", "image/jxsc")]
[VerifiedBy(ConformanceOracle.JpegXsReference, ConformanceOracle.SvtJpegXs)]
public readonly record struct JpegXsFile : IImageFormatReader<JpegXsFile>, IImageToRawImage<JpegXsFile>, IImageFromRawImage<JpegXsFile>,
  IImageFormatWriter<JpegXsFile>, IImageInfoReader<JpegXsFile> {

  static string IImageFormatMetadata<JpegXsFile>.PrimaryExtension => ".jxs";
  static string[] IImageFormatMetadata<JpegXsFile>.FileExtensions => [".jxs", ".jxsc"];
  static JpegXsFile IImageFormatReader<JpegXsFile>.FromSpan(ReadOnlySpan<byte> data) => JpegXsReader.FromSpan(data);
  static byte[] IImageFormatWriter<JpegXsFile>.ToBytes(JpegXsFile file) => JpegXsWriter.ToBytes(file);
  static bool? IImageFormatMetadata<JpegXsFile>.MatchesSignature(ReadOnlySpan<byte> header) => JpegXsReader.MatchesHeader(header);
  static ImageInfo? IImageInfoReader<JpegXsFile>.ReadImageInfo(ReadOnlySpan<byte> header) => JpegXsReader.ReadImageInfo(header);

  /// <summary>Width of the picture; for a Bayer mosaic twice that of its planes.</summary>
  public int Width { get; init; }

  /// <summary>Height of the picture; for a Bayer mosaic twice that of its planes.</summary>
  public int Height { get; init; }

  public JpegXsColorModel ColorModel { get; init; }

  /// <summary>Depth and sub-sampling of every component.</summary>
  public JpegXsComponent[] Components { get; init; }

  /// <summary>The samples of every component, row by row. A sub-sampled plane has the picture's size divided and rounded down.</summary>
  public ushort[][] Planes { get; init; }

  /// <summary>The colour filter arrangement when the planes are those of a sensor mosaic.</summary>
  public RawCfaPattern? BayerPattern { get; init; }

  /// <summary>Whether the colours have been multiplied by alpha.</summary>
  public bool IsPremultiplied { get; init; }

  /// <summary>The colour description, or null when the file has none.</summary>
  public RawImageColorInfo? ColorInfo { get; init; }

  /// <summary>An Exif block (a TIFF stream), or null.</summary>
  public byte[]? Exif { get; init; }

  /// <summary>An XMP packet, or null.</summary>
  public byte[]? Xmp { get; init; }

  /// <summary>Boxes that are carried along unread: <c>uuid</c>, <c>xml </c> and <c>jp2i</c>.</summary>
  public IReadOnlyList<(string Type, byte[] Data)>? OtherBoxes { get; init; }

  /// <summary>Comment segments of the codestream: the kind and the bytes.</summary>
  public IReadOnlyList<(int Kind, byte[] Data)>? Comments { get; init; }

  /// <summary>The size to keep to when writing, in bits per pixel; 0 writes without loss.</summary>
  public double BitsPerPixel { get; init; }

  public bool HasAlpha => this.Components is { Length: 4 } && this.ColorModel != JpegXsColorModel.Bayer;

  /// <summary>
  /// Hands out gray and R, G, B with 8 or 16 bits, Y, Cb, Cr as planes of their own depth, and a
  /// sensor mosaic as it is. Y, Cb, Cr with alpha has no such form and becomes RGBA.
  /// </summary>
  public static RawImage ToRawImage(JpegXsFile file) {
    var metadata = file.Exif != null || file.Xmp != null
      ? new ImageMetadata { Exif = file.Exif is { Length: > 0 } exif ? ExifCodec.TryParse(exif) : null, XmpPacket = file.Xmp }
      : null;
    var depth = file.Components.Max(component => component.BitDepth);
    var planes = file.Planes.Select((plane, i) => _ToDepth(plane, file.Components[i].BitDepth, depth)).ToArray();
    if (file.ColorModel == JpegXsColorModel.Bayer) {
      var mosaic = JpegXsColor.Mosaic(planes, file.Width / 2, file.Height / 2, file.BayerPattern!.Value);
      return new() {
        Width = file.Width, Height = file.Height, Format = PixelFormat.Cfa16, PixelData = _LittleEndian(mosaic),
        CfaInfo = new(file.BayerPattern.Value, depth), ColorInfo = file.ColorInfo, Metadata = metadata,
      };
    }

    if (file.ColorModel == JpegXsColorModel.YCbCr) {
      var yuv = _Yuv(file, planes, depth, file.HasAlpha ? null : metadata);
      return file.HasAlpha ? _WithAlpha(yuv, planes[3], depth, file.IsPremultiplied, metadata) : yuv;
    }

    var channels = planes.Length;
    var target = depth == 8 ? 8 : 16;
    for (var i = 0; i < channels; ++i)
      planes[i] = _ToDepth(planes[i], depth, target);
    if (file.IsPremultiplied)
      for (var i = 0; i < 3; ++i)
        planes[i] = _Unpremultiply(planes[i], planes[3], (1 << target) - 1);

    var pixels = new byte[(long)file.Width * file.Height * channels * (target / 8)];
    for (var i = 0; i < channels; ++i) {
      var plane = planes[i];
      if (target == 8)
        for (int k = 0, at = i; k < plane.Length; ++k, at += channels)
          pixels[at] = (byte)plane[k];
      else
        for (int k = 0, at = 2 * i; k < plane.Length; ++k, at += 2 * channels)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), plane[k]);
    }

    return new() {
      Width = file.Width, Height = file.Height,
      Format = (channels, target) switch {
        (1, 8) => PixelFormat.Gray8,
        (1, _) => PixelFormat.Gray16,
        (3, 8) => PixelFormat.Rgb24,
        (3, _) => PixelFormat.Rgb48,
        (_, 8) => PixelFormat.Rgba32,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels, ColorInfo = file.ColorInfo, Metadata = metadata,
    };
  }

  private static RawImage _Yuv(JpegXsFile file, ushort[][] planes, int depth, ImageMetadata? metadata) {
    var chroma = file.Components[1];
    var target = depth switch { 11 => 12, 13 => 14, 15 => 16, _ => depth };
    var format = (chroma.SubsamplingX, chroma.SubsamplingY, target) switch {
      (1, 1, 8) => PixelFormat.Yuv444P8,
      (1, 1, 9) => PixelFormat.Yuv444P9,
      (1, 1, 10) => PixelFormat.Yuv444P10,
      (1, 1, 12) => PixelFormat.Yuv444P12,
      (1, 1, 14) => PixelFormat.Yuv444P14,
      (1, 1, _) => PixelFormat.Yuv444P16,
      (2, 1, 8) => PixelFormat.Yuv422P8,
      (2, 1, 9) => PixelFormat.Yuv422P9,
      (2, 1, 10) => PixelFormat.Yuv422P10,
      (2, 1, 12) => PixelFormat.Yuv422P12,
      (2, 1, 14) => PixelFormat.Yuv422P14,
      (2, 1, _) => PixelFormat.Yuv422P16,
      (2, _, 8) => PixelFormat.Yuv420P8,
      (2, _, 9) => PixelFormat.Yuv420P9,
      (2, _, 10) => PixelFormat.Yuv420P10,
      (2, _, 12) => PixelFormat.Yuv420P12,
      (2, _, 14) => PixelFormat.Yuv420P14,
      (2, _, _) => PixelFormat.Yuv420P16,
      _ => throw new NotSupportedException($"JPEG XS colours sub-sampled {chroma.SubsamplingX}x{chroma.SubsamplingY} have no pixel format."),
    };

    // Odd pictures have a chroma column or row less than a planar picture expects: the last one is repeated.
    int width = file.Width / chroma.SubsamplingX, height = file.Height / chroma.SubsamplingY;
    int fullWidth = (file.Width + chroma.SubsamplingX - 1) / chroma.SubsamplingX, fullHeight = (file.Height + chroma.SubsamplingY - 1) / chroma.SubsamplingY;
    var samples = new ushort[(long)file.Width * file.Height + 2L * fullWidth * fullHeight];
    planes[0].CopyTo(samples, 0);
    for (var i = 1; i < 3; ++i) {
      var at = planes[0].Length + (i - 1) * fullWidth * fullHeight;
      for (var y = 0; y < fullHeight; ++y) {
        var row = samples.AsSpan(at + y * fullWidth, fullWidth);
        planes[i].AsSpan(Math.Min(y, height - 1) * width, width).CopyTo(row);
        row[width..].Fill(row[width - 1]);
      }
    }

    if (target != depth)
      foreach (ref var sample in samples.AsSpan())
        sample = (ushort)(sample << (target - depth));

    return new() {
      Width = file.Width, Height = file.Height, Format = format, ColorInfo = file.ColorInfo ?? JpegXsReader.DefaultYCbCr, Metadata = metadata,
      PixelData = target == 8 ? Array.ConvertAll(samples, sample => (byte)sample) : _LittleEndian(samples),
    };
  }

  private static RawImage _WithAlpha(RawImage yuv, ushort[] alpha, int depth, bool premultiplied, ImageMetadata? metadata) {
    var rgba = yuv.ToRgba32();
    var opacity = _ToDepth(alpha, depth, 8);
    for (var i = 0; i < opacity.Length; ++i) {
      rgba[4 * i + 3] = (byte)opacity[i];
      if (premultiplied && opacity[i] != 0)
        for (var k = 0; k < 3; ++k)
          rgba[4 * i + k] = (byte)Math.Min(255, (rgba[4 * i + k] * 255 + opacity[i] / 2) / opacity[i]);
    }

    return new() { Width = yuv.Width, Height = yuv.Height, Format = PixelFormat.Rgba32, PixelData = rgba, Metadata = metadata };
  }

  private static ushort[] _Unpremultiply(ushort[] plane, ushort[] alpha, int highest) {
    var result = new ushort[plane.Length];
    for (var i = 0; i < plane.Length; ++i)
      result[i] = alpha[i] == 0 ? plane[i] : (ushort)Math.Min(highest, ((long)plane[i] * highest + alpha[i] / 2) / alpha[i]);
    return result;
  }

  /// <summary>Stretches samples so that the brightest stays the brightest.</summary>
  private static ushort[] _ToDepth(ushort[] samples, int from, int to) {
    if (from == to)
      return samples;

    long source = (1 << from) - 1, target = (1 << to) - 1;
    return Array.ConvertAll(samples, sample => (ushort)((sample * target + source / 2) / source));
  }

  private static byte[] _LittleEndian(ushort[] samples) {
    var result = new byte[2L * samples.Length];
    for (var i = 0; i < samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2 * i), samples[i]);
    return result;
  }

  /// <summary>
  /// Takes gray, colour, planar Y, Cb, Cr and Bayer mosaics as they are, to be written without loss.
  /// Exif, XMP and the colour description are kept.
  /// </summary>
  public static JpegXsFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var metadata = image.Metadata;
    var file = new JpegXsFile {
      Width = image.Width, Height = image.Height, ColorInfo = image.ColorInfo,
      Exif = metadata?.Exif is { } exif ? ExifCodec.Write(exif) : null, Xmp = metadata?.XmpPacket,
    };
    if (image.Format == PixelFormat.Cfa16)
      return _FromMosaic(file, image);
    if (image.IsPlanarYuv && RawImage.YuvSubsampling(image.Format) is (1, 1) or (2, 1) or (2, 2))
      return _FromYuv(file, image);

    if (image.Format == PixelFormat.Rgb30)
      return _FromPacked(file, image);
    if (image.Format is PixelFormat.GrayF16 or PixelFormat.GrayF32)
      image = FastRawImageConverter.Convert(image, PixelFormat.Gray16);

    var gray = image.Format is PixelFormat.Gray8 or PixelFormat.Gray10 or PixelFormat.Gray16;
    if (!gray) {
      // Floating-point and deep pictures keep sixteen bits, the rest has eight.
      var deep = image.IsFloatingPoint || image.Format is PixelFormat.Rgb48 or PixelFormat.Rgba64 or PixelFormat.GrayAlpha32;
      var alpha = image.HasAlpha;
      image = FastRawImageConverter.Convert(image, (deep, alpha) switch {
        (false, false) => PixelFormat.Rgb24,
        (false, true) => PixelFormat.Rgba32,
        (true, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      });
    }

    var (channels, depth) = image.Format switch {
      PixelFormat.Gray8 => (1, 8),
      PixelFormat.Gray10 => (1, 10),
      PixelFormat.Gray16 => (1, 16),
      PixelFormat.Rgb24 => (3, 8),
      PixelFormat.Rgba32 => (4, 8),
      PixelFormat.Rgb48 => (3, 16),
      _ => (4, 16),
    };
    var pixels = image.PixelData;
    var planes = new ushort[channels][];
    for (var i = 0; i < channels; ++i) {
      var plane = planes[i] = new ushort[image.Width * image.Height];
      if (depth == 8)
        for (int k = 0, at = i; k < plane.Length; ++k, at += channels)
          plane[k] = pixels[at];
      else
        for (int k = 0, at = 2 * i; k < plane.Length; ++k, at += 2 * channels)
          plane[k] = depth == 10
            ? Math.Min((ushort)0x3FF, BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at)))
            : BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(at));
    }

    // An alpha channel that is opaque throughout says nothing.
    if (channels == 4 && !planes[3].AsSpan().ContainsAnyExcept((ushort)((1 << depth) - 1)))
      planes = planes[..3];

    return file with {
      ColorModel = gray ? JpegXsColorModel.Gray : JpegXsColorModel.Rgb, Planes = planes,
      Components = [.. Enumerable.Repeat(new JpegXsComponent(depth), planes.Length)],
    };
  }

  /// <summary>Ten bits per colour from a 32-bit word; its two top bits are not used.</summary>
  private static JpegXsFile _FromPacked(JpegXsFile file, RawImage image) {
    var planes = new ushort[3][];
    for (var i = 0; i < 3; ++i) {
      var plane = planes[i] = new ushort[image.Width * image.Height];
      for (var k = 0; k < plane.Length; ++k)
        plane[k] = (ushort)(BinaryPrimitives.ReadUInt32LittleEndian(image.PixelData.AsSpan(4 * k)) >> (10 * i) & 0x3FF);
    }

    return file with { ColorModel = JpegXsColorModel.Rgb, Planes = planes, Components = [new(10), new(10), new(10)] };
  }

  private static JpegXsFile _FromMosaic(JpegXsFile file, RawImage image) {
    if (image.CfaInfo is not { } info)
      throw new ArgumentException("A sensor mosaic without its filter arrangement cannot be written as JPEG XS.", nameof(image));
    if ((image.Width & 1) != 0 || (image.Height & 1) != 0)
      throw new ArgumentException($"JPEG XS stores mosaics of whole Bayer cells, not {image.Width}x{image.Height}.", nameof(image));

    var depth = Math.Max(8, info.BitDepth);
    var highest = (ushort)((1 << depth) - 1);
    var samples = MemoryMarshal.Cast<byte, ushort>(image.PixelData.AsSpan(0, image.Width * image.Height * 2)).ToArray();
    for (var i = 0; i < samples.Length; ++i) {
      var sample = BitConverter.IsLittleEndian ? samples[i] : BinaryPrimitives.ReverseEndianness(samples[i]);
      samples[i] = Math.Min(sample, highest);
    }

    return file with {
      ColorModel = JpegXsColorModel.Bayer, BayerPattern = info.Pattern,
      Planes = JpegXsColor.Split(samples, image.Width / 2, image.Height / 2, info.Pattern),
      Components = [.. Enumerable.Repeat(new JpegXsComponent(depth), 4)],
    };
  }

  private static JpegXsFile _FromYuv(JpegXsFile file, RawImage image) {
    var depth = RawImage.YuvBitDepth(image.Format);
    var (sx, sy) = RawImage.YuvSubsampling(image.Format);
    var highest = (1 << depth) - 1;
    var planes = new ushort[3][];
    for (var i = 0; i < 3; ++i) {
      var data = image.GetPlaneData(i);
      var plane = planes[i] = new ushort[depth == 8 ? data.Length : data.Length / 2];
      for (var k = 0; k < plane.Length; ++k)
        plane[k] = depth == 8 ? data[k] : (ushort)Math.Min(highest, BinaryPrimitives.ReadUInt16LittleEndian(data[(2 * k)..]));
    }

    // The format rounds the size of sub-sampled planes down, which would lose the last column or row
    // of an odd picture, and it needs two samples a side: such pictures get full-size colour planes.
    if (image.Width % sx != 0 || image.Height % sy != 0 || image.Width < 2 * sx || sy > 1 && image.Height < 4) {
      var (chromaWidth, _) = image.GetPlaneDimensions(1);
      for (var i = 1; i < 3; ++i) {
        var source = planes[i];
        var plane = planes[i] = new ushort[image.Width * image.Height];
        for (var y = 0; y < image.Height; ++y)
          for (var x = 0; x < image.Width; ++x)
            plane[y * image.Width + x] = source[y / sy * chromaWidth + x / sx];
      }

      (sx, sy) = (1, 1);
    }

    return file with {
      ColorModel = JpegXsColorModel.YCbCr, Planes = planes, Components = [new(depth), new(depth, sx, sy), new(depth, sx, sy)],
    };
  }
}
