using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.CupsRaster;

/// <summary>Turns pages into pictures and pictures into pages.</summary>
/// <remarks>
/// What the colour spaces look like on a screen is converted from <c>RasterDisplay.cxx</c> of rasterview
/// (Apache-2.0): inks take away from white one after the other, and measured colours are shown in sRGB. Unlike there,
/// samples of 16 bits stay 16 bits, opacity stays opacity, and planar pages are drawn too.
/// </remarks>
internal static class CupsRasterPainter {

  /// <summary>What the texts of a page are called when a picture carries them.</summary>
  private const string _KEYWORD_PREFIX = "CUPS.";

  private const string _COLOR_SPACE = _KEYWORD_PREFIX + "ColorSpace";

  /// <summary>The resolution of pages made from pictures that state none: a pixel is a point then.</summary>
  private const int _POINTS_PER_INCH = 72;

  private const float _D65_X = (float)(0.412453 + 0.357580 + 0.180423);
  private const float _D65_Z = (float)(0.019334 + 0.119193 + 0.950227);

  // Red, green and blue that each ink takes away, in 255ths. Every ink that has no colour here takes away all.
  private static readonly (int R, int G, int B)[] _cmy = [(255, 0, 0), (0, 255, 0), (0, 0, 255)];
  private static readonly (int R, int G, int B)[] _ymck = [(0, 0, 255), (0, 255, 0), (255, 0, 0)];
  private static readonly (int R, int G, int B)[] _kcmy = [(255, 255, 255), (255, 0, 0), (0, 255, 0), (0, 0, 255), (127, 0, 0), (0, 127, 0)];
  private static readonly (int R, int G, int B)[] _device6 = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255), (127, 0, 0), (0, 127, 0)];

  /// <summary>Draws a page.</summary>
  public static RawImage Draw(CupsRasterPage page) {
    var header = page.Header;
    if ((long)header.Width * header.Height > Array.MaxLength)
      throw new InvalidDataException($"A picture of {header.Width} x {header.Height} pixels is too large.");

    var pixels = page.ReadPixels();
    var colors = header.Colors;
    var (format, bytes, palette) = colors == 1 ? _DrawGray(header, pixels) : _DrawColors(header, pixels, colors);
    return new() {
      Width = header.Width,
      Height = header.Height,
      Format = format,
      PixelData = bytes,
      Palette = palette,
      PaletteCount = (palette?.Length ?? 0) / 3,
      ColorInfo = header.ColorSpace == CupsRasterColorSpace.AdobeRgb
        ? new() { Range = RawColorRange.Full, Primaries = RawColorPrimaries.AdobeRgb, Transfer = RawTransferCharacteristic.Gamma22, Matrix = RawMatrixCoefficients.Identity }
        : null,
      Metadata = new() {
        DpiX = header.HorizontalResolution,
        DpiY = header.VerticalResolution,
        TextEntries = [.. _Texts(header)],
      },
    };
  }

  private static IEnumerable<TextMetadataEntry> _Texts(CupsRasterHeader header) {
    yield return new(_COLOR_SPACE, header.ColorSpace.ToString());
    foreach (var (name, text) in new[] {
      (nameof(header.MediaColor), header.MediaColor), (nameof(header.MediaType), header.MediaType), (nameof(header.OutputType), header.OutputType),
      (nameof(header.RenderingIntent), header.RenderingIntent), (nameof(header.PageSizeName), header.PageSizeName),
    })
      if (text.Length > 0)
        yield return new(_KEYWORD_PREFIX + name, text);
  }

  private static (PixelFormat Format, byte[] Pixels, byte[]? Palette) _DrawGray(CupsRasterHeader header, byte[] pixels) {
    var isInk = !header.IsAdditive;
    switch (header.BitsPerColor) {
      case 1:
        // Pictures have no gaps between their lines.
        pixels = PackedRows.DropRowPadding(pixels, header.Width, header.Height, 1, header.BytesPerLine);
        return (PixelFormat.Indexed1, pixels, isInk ? [255, 255, 255, 0, 0, 0] : [0, 0, 0, 255, 255, 255]);
      case 2 or 4: {
        var samples = PackedRows.Unpack(pixels, header.Width, header.Height, header.BitsPerColor);
        var step = 255 / ((1 << header.BitsPerColor) - 1);
        for (var i = 0; i < samples.Length; ++i)
          samples[i] = (byte)(isInk ? 255 - samples[i] * step : samples[i] * step);

        return (PixelFormat.Gray8, samples, null);
      }
      default:
        if (isInk)
          _Invert(pixels);

        return (header.BitsPerColor == 8 ? PixelFormat.Gray8 : PixelFormat.Gray16, pixels, null);
    }
  }

  private static void _Invert(Span<byte> samples) {
    foreach (ref var sample in samples)
      sample = (byte)~sample;
  }

  private static (PixelFormat Format, byte[] Pixels, byte[]? Palette) _DrawColors(CupsRasterHeader header, byte[] pixels, int colors) {
    var space = header.ColorSpace;
    var isDeep = header.BitsPerColor == 16;
    var hasAlpha = space == CupsRasterColorSpace.Rgba;
    var format = (isDeep, hasAlpha) switch {
      (false, false) => PixelFormat.Rgb24,
      (false, true) => PixelFormat.Rgba32,
      (true, false) => PixelFormat.Rgb48,
      (true, true) => PixelFormat.Rgba64,
    };

    // These are stored as they are drawn.
    var isPlain = header.IsAdditive && space != CupsRasterColorSpace.Rgbw || hasAlpha;
    if (isPlain && header is { ColorOrder: CupsRasterColorOrder.Chunked, BitsPerColor: >= 8 })
      return (format, pixels, null);

    var channels = hasAlpha ? 4 : 3;
    var size = (isDeep ? 2 : 1) * channels;
    var length = (long)header.Width * header.Height * size;
    if (length > Array.MaxLength)
      throw new InvalidDataException($"A picture of {length} bytes is too large.");

    var result = new byte[length];
    var inks = _InksOf(space);
    var maximum = isDeep ? ushort.MaxValue : byte.MaxValue;
    Span<int> color = stackalloc int[colors];
    Span<int> light = stackalloc int[4];
    var target = 0;
    for (var y = 0; y < header.Height; ++y)
      for (var x = 0; x < header.Width; ++x) {
        for (var i = 0; i < colors; ++i)
          color[i] = _Sample(header, pixels, colors, x, y, i);

        if (isPlain)
          color.CopyTo(light);
        else if (header.IsColorimetric)
          _ShowMeasured(space, color, isDeep, light);
        else if (space == CupsRasterColorSpace.Rgbw)
          for (var i = 0; i < 3; ++i)
            light[i] = Math.Max(0, color[i] + color[3] - maximum);
        else
          _ShowInks(color, inks, maximum, light);

        for (var i = 0; i < channels; ++i)
          if (isDeep) {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(target), (ushort)light[i]);
            target += 2;
          } else
            result[target++] = (byte)light[i];
      }

    return (format, result, null);
  }

  /// <summary>One colour of one pixel, spread over 0 to 255 where it has fewer than 8 bits.</summary>
  private static int _Sample(CupsRasterHeader header, byte[] pixels, int colors, int x, int y, int color) {
    var bits = header.BitsPerColor;
    long line;
    long bit;
    switch (header.ColorOrder) {
      case CupsRasterColorOrder.Chunked:
        // Where a pixel has room to spare, it is in front.
        line = y;
        bit = (long)x * header.BitsPerPixel + header.BitsPerPixel - (colors - color) * bits;
        break;
      case CupsRasterColorOrder.Banded:
        line = y;
        bit = (long)color * (header.BytesPerLine / colors) * 8 + (long)x * bits;
        break;
      default:
        line = (long)color * header.Height + y;
        bit = (long)x * bits;
        break;
    }

    var at = line * header.BytesPerLine + bit / 8;
    if (bits == 16)
      return pixels[at] << 8 | pixels[at + 1];
    if (bits == 8)
      return pixels[at];

    var highest = (1 << bits) - 1;
    return (pixels[at] >> (8 - bits - (int)(bit % 8)) & highest) * (255 / highest);
  }

  private static (int R, int G, int B)[] _InksOf(CupsRasterColorSpace space) => space switch {
    CupsRasterColorSpace.Cmy or CupsRasterColorSpace.Cmyk or CupsRasterColorSpace.Device3 or CupsRasterColorSpace.Device4 => _cmy,
    CupsRasterColorSpace.Ymc or CupsRasterColorSpace.Ymck or CupsRasterColorSpace.Gmck or CupsRasterColorSpace.Gmcs => _ymck,
    CupsRasterColorSpace.Kcmy or CupsRasterColorSpace.KcmyCm => _kcmy,
    CupsRasterColorSpace.Device6 => _device6,
    _ => [],
  };

  private static void _ShowInks(ReadOnlySpan<int> color, (int R, int G, int B)[] inks, int maximum, Span<int> light) {
    var (r, g, b) = (maximum, maximum, maximum);
    for (var i = 0; i < color.Length; ++i) {
      var ink = i < inks.Length ? inks[i] : (R: 255, G: 255, B: 255);
      r -= color[i] * ink.R / 255;
      g -= color[i] * ink.G / 255;
      b -= color[i] * ink.B / 255;
    }

    light[0] = Math.Max(0, r);
    light[1] = Math.Max(0, g);
    light[2] = Math.Max(0, b);
  }

  private static void _ShowMeasured(CupsRasterColorSpace space, ReadOnlySpan<int> color, bool isDeep, Span<int> light) {
    float x, y, z;
    if (space == CupsRasterColorSpace.CieXyz) {
      var scale = isDeep ? 59577.2727f : 231.8181f;
      (x, y, z) = (color[0] / scale, color[1] / scale, color[2] / scale);
    } else {
      var l = color[0] / (isDeep ? 655.35f : 2.55f);
      var a = isDeep ? color[1] / 256f - 128f : color[1] - 128f;
      var b = isDeep ? color[2] / 256f - 128f : color[2] - 128f;
      var p = l < 8 ? (float)(l / 903.3) : (l + 16f) / 116f;
      x = (float)(_D65_X * Math.Pow(p + a * 0.002, 3));
      y = (float)Math.Pow(p, 3);
      z = (float)(_D65_Z * Math.Pow(p - b * 0.005, 3));
    }

    var maximum = isDeep ? ushort.MaxValue : byte.MaxValue;
    light[0] = Curve(3.240479f * x - 1.537150f * y - 0.498535f * z);
    light[1] = Curve(-0.969256f * x + 1.875992f * y + 0.041556f * z);
    light[2] = Curve(0.055648f * x - 0.204043f * y + 1.057311f * z);

    int Curve(float linear) => linear <= 0 ? 0 : (int)Math.Clamp(maximum * (1.055 * Math.Pow(linear, 0.41666) - 0.055) + 0.5, 0, maximum);
  }

  /// <summary>Makes a page of a picture without losing anything the kind of file can hold.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="isPwg">Whether the page is for PWG raster, which knows neither opacity nor light of one bit.</param>
  /// <param name="pageCount">How many pages the file is to have.</param>
  /// <remarks>
  /// Black and white become a bit, grey is written as sRGB grey, colour as sRGB, all with 8 or 16 bits. A picture
  /// that was drawn from a page of black ink or in Adobe RGB is written as that again.
  /// </remarks>
  public static CupsRasterPage Make(RawImage image, bool isPwg, int pageCount) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A page needs a picture of at least one pixel.", nameof(image));

    var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var (keyword, text, _, _, _) in image.Metadata?.TextEntries ?? [])
      if (keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase) && text.Length < CupsRasterHeader.TextSize && text.All(static c => c is >= ' ' and <= '~'))
        texts[keyword] = text;

    var wanted = Enum.TryParse<CupsRasterColorSpace>(texts.GetValueOrDefault(_COLOR_SPACE), out var stated) ? stated : (CupsRasterColorSpace?)null;
    var (space, bits, pixels) = _PixelsOf(image, isPwg, wanted);
    var colors = CupsRasterHeader.ColorsOf(space, bits);
    var dpiX = _Resolution(image.Metadata?.DpiX);
    var dpiY = _Resolution(image.Metadata?.DpiY);
    var length = CupsRasterHeader.LineBytes(CupsRasterColorOrder.Chunked, colors, bits, image.Width);
    var width = image.Width * 72.0 / dpiX;
    var height = image.Height * 72.0 / dpiY;
    var points = (Width: (int)Math.Ceiling(width), Length: (int)Math.Ceiling(height));
    var common = new CupsRasterHeader {
      MediaColor = texts.GetValueOrDefault(_KEYWORD_PREFIX + nameof(CupsRasterHeader.MediaColor), ""),
      MediaType = texts.GetValueOrDefault(_KEYWORD_PREFIX + nameof(CupsRasterHeader.MediaType), ""),
      OutputType = texts.GetValueOrDefault(_KEYWORD_PREFIX + nameof(CupsRasterHeader.OutputType), ""),
      RenderingIntent = texts.GetValueOrDefault(_KEYWORD_PREFIX + nameof(CupsRasterHeader.RenderingIntent), ""),
      PageSizeName = texts.GetValueOrDefault(_KEYWORD_PREFIX + nameof(CupsRasterHeader.PageSizeName), ""),
      HorizontalResolution = dpiX,
      VerticalResolution = dpiY,
      NumCopies = 1,
      PageSize = points,
      Width = image.Width,
      Height = image.Height,
      BitsPerColor = bits,
      BitsPerPixel = CupsRasterHeader.PixelBits(CupsRasterColorOrder.Chunked, colors, bits),
      BytesPerLine = checked((int)length),
      ColorSpace = space,
      StatedColors = colors,
    };

    // What PWG raster has no use for has to stay zero there.
    var header = isPwg
      ? new CupsRasterHeader(common) {
        MediaClass = CupsRasterHeader.PwgMediaClass,
        TotalPageCount = pageCount,
        CrossFeedTransform = 1,
        FeedTransform = 1,
        ImageBox = (0, 0, image.Width, image.Height),
      }
      : new CupsRasterHeader(common) {
        ImagingBoundingBox = (0, 0, points.Width, points.Length),
        BorderlessScalingFactor = 1,
        ExactPageSize = ((float)width, (float)height),
        ExactImagingBoundingBox = (0, 0, (float)width, (float)height),
      };

    return new(header, pixels);
  }

  private static int _Resolution(double? dpi) => dpi is >= 0.5 and <= 1_000_000 ? (int)Math.Round(dpi.Value) : _POINTS_PER_INCH;

  private static (CupsRasterColorSpace Space, int Bits, byte[] Pixels) _PixelsOf(RawImage image, bool isPwg, CupsRasterColorSpace? wanted) {
    var traits = RawPixelFormats.Get(image.Format);
    var isDeep = !image.IsIndexed && traits.ComponentBitDepth > 8 || image.Format is PixelFormat.Rgb30;
    var count = checked((long)image.Width * image.Height);
    if (image.HasAlpha) {
      var rgba = image.EnsureFormat(isDeep ? PixelFormat.Rgba64 : PixelFormat.Rgba32).PixelData;
      if (!isPwg)
        return (CupsRasterColorSpace.Rgba, isDeep ? 16 : 8, _Exact(rgba, count * (isDeep ? 8 : 4)));

      return (CupsRasterColorSpace.Srgb, isDeep ? 16 : 8, isDeep ? _OverWhite16(rgba, count) : _OverWhite8(rgba, count));
    }

    if (_BitsOf(image, wanted == CupsRasterColorSpace.W && !isPwg) is { } bits)
      return (wanted == CupsRasterColorSpace.W && !isPwg ? CupsRasterColorSpace.W : CupsRasterColorSpace.K, 1, bits);

    if (_IsGray(image)) {
      var gray = _Exact(image.EnsureFormat(isDeep ? PixelFormat.Gray16 : PixelFormat.Gray8).PixelData, count * (isDeep ? 2 : 1));
      if (wanted == CupsRasterColorSpace.K) {
        _Invert(gray);
        return (CupsRasterColorSpace.K, isDeep ? 16 : 8, gray);
      }

      return (wanted == CupsRasterColorSpace.W && !isPwg ? CupsRasterColorSpace.W : CupsRasterColorSpace.Sw, isDeep ? 16 : 8, gray);
    }

    var isAdobe = wanted == CupsRasterColorSpace.AdobeRgb || image.ColorInfo?.Primaries == RawColorPrimaries.AdobeRgb;
    return (
      isAdobe ? CupsRasterColorSpace.AdobeRgb : wanted == CupsRasterColorSpace.Rgb ? CupsRasterColorSpace.Rgb : CupsRasterColorSpace.Srgb,
      isDeep ? 16 : 8,
      _Exact(image.EnsureFormat(isDeep ? PixelFormat.Rgb48 : PixelFormat.Rgb24).PixelData, count * (isDeep ? 6 : 3)));
  }

  /// <summary>A copy of the pixels without anything behind them.</summary>
  private static byte[] _Exact(byte[] pixels, long length) => pixels[..checked((int)length)];

  /// <summary>The bits of a picture that holds nothing but black and white, or <c>null</c>.</summary>
  private static byte[]? _BitsOf(RawImage image, bool isLight) {
    if (image.Format != PixelFormat.Indexed1 && image is not { Format: PixelFormat.Indexed8, PaletteCount: 1 or 2 } || image.Palette is not { Length: >= 3 } palette)
      return null;

    // 0 for black, 1 for white. A bit without a colour of its own is not used.
    Span<int> meaning = stackalloc int[2];
    for (var i = 0; i < 2; ++i) {
      var entry = i * 3 + 3 <= palette.Length && i < Math.Max(1, image.PaletteCount) ? palette.AsSpan(i * 3, 3) : [0, 0, 0];
      if (entry.SequenceEqual<byte>([0, 0, 0]))
        meaning[i] = 0;
      else if (entry.SequenceEqual<byte>([255, 255, 255]))
        meaning[i] = 1;
      else
        return null;
    }

    var stride = BilevelRows.Stride(image.Width);
    var bits = image.Format == PixelFormat.Indexed1
      ? PackedRows.AddRowPadding(image.PixelData, image.Width, image.Height, 1, stride)
      : BilevelRows.Pack(image.PixelData, image.Width, image.Height);
    var set = isLight ? 1 : 0;
    for (var i = 0; i < bits.Length; ++i)
      bits[i] = (byte)((meaning[1] == set ? bits[i] : 0) | (meaning[0] == set ? ~bits[i] : 0));

    if (image.Width % 8 is > 0 and var used)
      for (var end = stride - 1; end < bits.Length; end += stride)
        bits[end] &= (byte)(0xFF00 >> used);

    return bits;
  }

  private static bool _IsGray(RawImage image) {
    if (!image.IsIndexed)
      return image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayF16 or PixelFormat.GrayF32;
    if (image.Palette is not { } palette)
      return false;

    for (var i = 0; i + 3 <= palette.Length && i < image.PaletteCount * 3; i += 3)
      if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
        return false;

    return true;
  }

  /// <summary>Lays a picture on white paper, which is what a page shows where there is none.</summary>
  private static byte[] _OverWhite8(byte[] rgba, long count) {
    var result = new byte[checked(count * 3)];
    for (var i = 0; i < count; ++i) {
      int alpha = rgba[i * 4 + 3];
      for (var c = 0; c < 3; ++c)
        result[i * 3 + c] = (byte)((rgba[i * 4 + c] * alpha + 255 * (255 - alpha) + 127) / 255);
    }

    return result;
  }

  private static byte[] _OverWhite16(byte[] rgba, long count) {
    var result = new byte[checked(count * 6)];
    for (var i = 0; i < count; ++i) {
      long alpha = BinaryPrimitives.ReadUInt16BigEndian(rgba.AsSpan(i * 8 + 6));
      for (var c = 0; c < 3; ++c) {
        var value = BinaryPrimitives.ReadUInt16BigEndian(rgba.AsSpan(i * 8 + c * 2)) * alpha + 65535L * (65535 - alpha);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 6 + c * 2), (ushort)((value + 32767) / 65535));
      }
    }

    return result;
  }
}
