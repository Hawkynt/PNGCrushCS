using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs.Jpeg2000;

/// <summary>Turns decoded component planes into a <see cref="RawImage"/> that keeps their depth and sub-sampling.</summary>
internal static class Jpeg2000PictureReader {

  private static readonly (int Dx, int Dy, int Depth, PixelFormat Format)[] _Planar = [
    (2, 2, 8, PixelFormat.Yuv420P8), (2, 2, 9, PixelFormat.Yuv420P9), (2, 2, 10, PixelFormat.Yuv420P10),
    (2, 2, 12, PixelFormat.Yuv420P12), (2, 2, 14, PixelFormat.Yuv420P14), (2, 2, 16, PixelFormat.Yuv420P16),
    (2, 1, 8, PixelFormat.Yuv422P8), (2, 1, 9, PixelFormat.Yuv422P9), (2, 1, 10, PixelFormat.Yuv422P10),
    (2, 1, 12, PixelFormat.Yuv422P12), (2, 1, 14, PixelFormat.Yuv422P14), (2, 1, 16, PixelFormat.Yuv422P16),
    (1, 1, 8, PixelFormat.Yuv444P8), (1, 1, 9, PixelFormat.Yuv444P9), (1, 1, 10, PixelFormat.Yuv444P10),
    (1, 1, 12, PixelFormat.Yuv444P12), (1, 1, 14, PixelFormat.Yuv444P14), (1, 1, 16, PixelFormat.Yuv444P16),
    (1, 2, 8, PixelFormat.Yuv440P8), (1, 2, 10, PixelFormat.Yuv440P10), (1, 2, 12, PixelFormat.Yuv440P12), (1, 2, 16, PixelFormat.Yuv440P16),
    (4, 1, 8, PixelFormat.Yuv411P8), (4, 4, 8, PixelFormat.Yuv410P8),
  ];

  /// <summary>Puts two field pictures on alternate rows; <paramref name="top"/> holds the first row.</summary>
  internal static Jpeg2000Planes Weave(Jpeg2000Planes top, Jpeg2000Planes bottom) {
    if (top.Width != bottom.Width || top.Planes.Length != bottom.Planes.Length || top.Height - bottom.Height is not (0 or 1))
      throw new InvalidDataException("The two fields of a JPEG 2000 picture differ in size or components.");

    var planes = new Jpeg2000Plane[top.Planes.Length];
    for (var c = 0; c < planes.Length; ++c) {
      var a = top.Planes[c];
      var b = bottom.Planes[c];
      if (a.Width != b.Width || a.Precision != b.Precision || a.Dx != b.Dx || a.Dy != b.Dy)
        throw new InvalidDataException("The two fields of a JPEG 2000 picture differ in their components.");

      var height = (top.Height + bottom.Height + a.Dy - 1) / a.Dy;
      var samples = new int[a.Width * height];
      for (var y = 0; y < height; ++y) {
        var field = (y & 1) == 0 ? a : b;
        Array.Copy(field.Samples, Math.Min(y >> 1, field.Height - 1) * a.Width, samples, y * a.Width, a.Width);
      }

      planes[c] = a with { Height = height, Samples = samples };
    }

    return new(top.Width, top.Height + bottom.Height, planes);
  }

  internal static RawImage ToRawImage(Jpeg2000Planes picture, Jpeg2000PictureHeader? header) {
    if (header?.ColourSpace is { } space && !header.IsLumaChroma
        && space is not (Jpeg2000PictureHeader.BI_LEVEL_WHITE_ZERO or 15 or Jpeg2000PictureHeader.SRGB or Jpeg2000PictureHeader.GREY or 20 or 21))
      throw new NotSupportedException($"JPEG 2000 colour space {space} is not supported; grey, RGB and YCbCr are.");

    var planes = _Channels(picture, header);
    if (planes.Length > 4)
      throw new NotSupportedException($"A JPEG 2000 picture with {planes.Length} channels is not supported; one to four are.");

    var alpha = header?.AlphaChannel ?? (planes.Length is 2 or 4 ? planes.Length - 1 : -1);
    if (alpha >= 0 && (planes.Length is not (2 or 4) || alpha != planes.Length - 1))
      throw new NotSupportedException("JPEG 2000 opacity is supported as the last of two or four channels.");

    if (planes.Length < 3)
      return _Grey(picture, planes, header?.ColourSpace == Jpeg2000PictureHeader.BI_LEVEL_WHITE_ZERO);

    var subsampled = planes[1].Dx != 1 || planes[1].Dy != 1;
    if (planes[0].Dx != 1 || planes[0].Dy != 1 || planes[2].Dx != planes[1].Dx || planes[2].Dy != planes[1].Dy || alpha == 3 && (planes[3].Dx != 1 || planes[3].Dy != 1))
      throw new NotSupportedException("JPEG 2000 components are supported with full-size luma, opacity and equally sub-sampled chroma.");

    if (!subsampled && header?.IsLumaChroma != true)
      return _Interleaved(picture, planes, header?.ColorInfo);

    var yuv = _LumaChroma(picture, planes, header?.ColorInfo);
    return alpha < 0 ? yuv : _WithAlpha(yuv, planes[3]);
  }

  /// <summary>Applies the palette and component mapping (I.5.3.5), where the header has them.</summary>
  private static Jpeg2000Plane[] _Channels(Jpeg2000Planes picture, Jpeg2000PictureHeader? header) {
    if (header?.Palette is not { } palette)
      return picture.Planes;

    var mapping = header.Mapping;
    if (mapping == null) {
      mapping = new (int, int)[palette.Length];
      for (var i = 0; i < mapping.Length; ++i)
        mapping[i] = (0, i);
    }

    var result = new Jpeg2000Plane[mapping.Length];
    for (var i = 0; i < result.Length; ++i) {
      var (component, column) = mapping[i];
      if (component >= picture.Planes.Length || column >= palette.Length)
        throw new InvalidDataException("The JPEG 2000 component mapping names a component or a palette column that does not exist.");

      var source = picture.Planes[component];
      if (column < 0) {
        result[i] = source;
        continue;
      }

      var entries = palette[column];
      var samples = new int[source.Samples.Length];
      for (var s = 0; s < samples.Length; ++s)
        samples[s] = entries[Math.Min(source.Samples[s], entries.Length - 1)];
      result[i] = source with { Precision = header.PaletteDepths[column], Samples = samples };
    }

    return result;
  }

  private static int _Precision(Jpeg2000Plane[] planes) {
    var result = 0;
    foreach (var plane in planes)
      result = Math.Max(result, plane.Precision);
    return result;
  }

  /// <summary>Scales a sample so that zero stays zero and full scale stays full scale; it comes back exactly when scaled down again.</summary>
  private static int _Scale(int value, int from, int to) => from == to ? value
    : from > to ? value >> (from - to)
    : (int)(((long)value * ((1 << to) - 1) + ((1 << from) - 1) / 2) / ((1 << from) - 1));

  private static RawImage _Grey(Jpeg2000Planes picture, Jpeg2000Plane[] planes, bool invert) {
    foreach (var plane in planes)
      if (plane.Dx != 1 || plane.Dy != 1)
        throw new NotSupportedException("A sub-sampled JPEG 2000 grey picture is not supported.");

    if (invert)
      planes = [planes[0] with { Samples = Array.ConvertAll(planes[0].Samples, v => ((1 << planes[0].Precision) - 1) - v) }, .. planes[1..]];

    if (planes.Length != 1 || planes[0].Precision != 10)
      return _Interleaved(picture, planes);

    var pixels = new byte[picture.Width * picture.Height * 2];
    for (var i = 0; i < planes[0].Samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * i), (ushort)planes[0].Samples[i]);
    return new() { Width = picture.Width, Height = picture.Height, Format = PixelFormat.Gray10, PixelData = pixels };
  }

  /// <summary>Grey or RGB, with or without opacity, at eight bits or at sixteen (big-endian).</summary>
  private static RawImage _Interleaved(Jpeg2000Planes picture, Jpeg2000Plane[] planes, RawImageColorInfo? colour = null) {
    var deep = _Precision(planes) > 8;
    var channels = planes.Length;
    var pixels = new byte[checked(picture.Width * picture.Height * channels * (deep ? 2 : 1))];
    for (var c = 0; c < channels; ++c) {
      var plane = planes[c];
      for (var i = 0; i < plane.Samples.Length; ++i)
        if (deep)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(2 * (i * channels + c)), (ushort)_Scale(plane.Samples[i], plane.Precision, 16));
        else
          pixels[i * channels + c] = (byte)_Scale(plane.Samples[i], plane.Precision, 8);
    }

    return new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = (channels, deep) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.Gray16,
        (2, false) => PixelFormat.GrayAlpha16,
        (2, true) => PixelFormat.GrayAlpha32,
        (3, false) => PixelFormat.Rgb24,
        (3, true) => PixelFormat.Rgb48,
        (_, false) => PixelFormat.Rgba32,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
      ColorInfo = colour,
    };
  }

  /// <summary>Planar YCbCr at the coded depth, or the next depth there is a format for.</summary>
  private static RawImage _LumaChroma(Jpeg2000Planes picture, Jpeg2000Plane[] planes, RawImageColorInfo? colour) {
    var precision = _Precision(planes[..3]);
    var (dx, dy) = (planes[1].Dx, planes[1].Dy);
    var index = Array.FindIndex(_Planar, f => f.Dx == dx && f.Dy == dy && f.Depth >= Math.Min(precision, 16));
    if (index < 0)
      throw new NotSupportedException($"JPEG 2000 YCbCr with {precision} bits and chroma sub-sampled {dx}x{dy} is not supported.");

    var (_, _, depth, format) = _Planar[index];
    var bytes = depth > 8 ? 2 : 1;
    var pixels = new byte[(planes[0].Samples.Length + planes[1].Samples.Length + planes[2].Samples.Length) * bytes];
    var at = 0;
    for (var c = 0; c < 3; ++c) {
      // A shift rather than a scale keeps the neutral chroma value and the limited range where the wider depth has them.
      var shift = depth - planes[c].Precision;
      foreach (var sample in planes[c].Samples) {
        var value = shift >= 0 ? sample << shift : sample >> -shift;
        if (bytes == 1)
          pixels[at] = (byte)value;
        else
          BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(at), (ushort)value);
        at += bytes;
      }
    }

    return new() { Width = picture.Width, Height = picture.Height, Format = format, PixelData = pixels, ColorInfo = colour };
  }

  /// <summary>YCbCr with opacity as RGBA, since no planar format has a fourth plane; more than eight bits give sixteen.</summary>
  private static RawImage _WithAlpha(RawImage yuv, Jpeg2000Plane alpha) {
    var depth = RawImage.YuvBitDepth(yuv.Format);
    var deep = depth > 8 || alpha.Precision > 8;
    var (dx, dy) = RawImage.YuvSubsampling(yuv.Format);
    var chromaWidth = (yuv.Width + dx - 1) / dx;
    var luma = yuv.GetPlaneData(0);
    var cb = yuv.GetPlaneData(1);
    var cr = yuv.GetPlaneData(2);
    var full = yuv.ColorInfo?.Range == RawColorRange.Full;
    var bt709 = yuv.ColorInfo?.Matrix is { } matrix and not RawMatrixCoefficients.Unspecified
      ? matrix == RawMatrixCoefficients.Bt709
      : yuv.Width >= 720 || yuv.Height >= 576;
    var (kr, kb) = bt709 ? (0.2126, 0.0722) : (0.299, 0.114);
    var unit = 1 << (depth - 8);
    var (black, lumaRange, chromaRange) = full ? (0.0, 256.0 * unit - 1, 256.0 * unit - 1) : (16.0 * unit, 219.0 * unit, 224.0 * unit);
    var maximum = deep ? 65535 : 255;
    var pixels = new byte[yuv.Width * yuv.Height * (deep ? 8 : 4)];
    Span<int> rgba = stackalloc int[4];
    for (var y = 0; y < yuv.Height; ++y)
      for (var x = 0; x < yuv.Width; ++x) {
        var i = y * yuv.Width + x;
        var chroma = y / dy * chromaWidth + x / dx;
        var l = (_Sample(luma, i, depth) - black) / lumaRange;
        var u = (_Sample(cb, chroma, depth) - 128.0 * unit) / chromaRange;
        var v = (_Sample(cr, chroma, depth) - 128.0 * unit) / chromaRange;
        var red = l + 2 * (1 - kr) * v;
        var blue = l + 2 * (1 - kb) * u;
        rgba[0] = _Quantise(red, maximum);
        rgba[1] = _Quantise((l - kr * red - kb * blue) / (1 - kr - kb), maximum);
        rgba[2] = _Quantise(blue, maximum);
        rgba[3] = _Scale(alpha.Samples[i], alpha.Precision, deep ? 16 : 8);
        for (var c = 0; c < 4; ++c)
          if (deep)
            BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(8 * i + 2 * c), (ushort)rgba[c]);
          else
            pixels[4 * i + c] = (byte)rgba[c];
      }

    return new() { Width = yuv.Width, Height = yuv.Height, Format = deep ? PixelFormat.Rgba64 : PixelFormat.Rgba32, PixelData = pixels };
  }

  private static int _Sample(ReadOnlySpan<byte> plane, int index, int depth)
    => depth > 8 ? BinaryPrimitives.ReadUInt16LittleEndian(plane[(2 * index)..]) : plane[index];

  private static int _Quantise(double value, int maximum) => (int)Math.Round(Math.Clamp(value, 0, 1) * maximum);
}
