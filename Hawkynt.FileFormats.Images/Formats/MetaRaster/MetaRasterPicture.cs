using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.MetaRaster;

/// <summary>Draws the samples of a raster and makes samples of pictures.</summary>
internal static class MetaRasterPicture {

  /// <summary>What the text entries a picture carries start with.</summary>
  internal const string KeywordPrefix = "MRF.";

  private const string _TYPE = "DataType";
  private const string _NO_DATA = "NoData";
  private const string _LOWEST = "LowestValue";
  private const string _HIGHEST = "HighestValue";
  private const string _BOUNDING_BOX = "BoundingBox";
  private const string _PROJECTION = "Projection";

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>Whether a sample holds no data. Headers print fractions with fewer digits than they have.</summary>
  private static bool _IsGap(double value, double? marker, MetaRasterSampleType type)
    => double.IsNaN(value) || marker is { } gap && (value == gap || type == MetaRasterSampleType.Float32 && (float)value == (float)gap);

  /// <summary>Draws one band in grey, in the colours of the palette or with alpha, or three in colour.</summary>
  /// <param name="header">What the raster's header says.</param>
  /// <param name="samples">The samples of the bands to draw.</param>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="first">The first of the bands.</param>
  /// <param name="bands">How many bands there are; two and four end with alpha.</param>
  public static RawImage Draw(MetaRasterHeader header, byte[] samples, int width, int height, int first, int bands) {
    var (type, size, count) = (header.SampleType, header.SampleSize, width * height);
    if (header.Palette is { } colors && bands == 1 && type == MetaRasterSampleType.Byte)
      return _DrawIndexed(header, samples, width, height, colors);

    var gaps = new double?[bands];
    for (var band = 0; band < bands; ++band)
      gaps[band] = header.NoDataOf(first + band);

    // Whether any pixel lacks data in all of its bands.
    var hasAlpha = bands is 2 or 4;
    bool[]? isGap = null;
    if (!hasAlpha && (header.NoData.Count > 0 || MetaRasterSamples.IsFraction(type)))
      for (int i = 0, at = 0; i < count; ++i) {
        var isEmpty = true;
        for (var band = 0; band < bands; ++band, at += size)
          isEmpty = isEmpty && _IsGap(MetaRasterSamples.Load(samples.AsSpan(at), type), gaps[band], type);

        if (isEmpty)
          (isGap ??= new bool[count])[i] = true;
      }

    var (depth, isSpread, lowest, highest) = _ScaleOf(samples, type, bands, gaps);
    var entries = _EntriesOf(header, gaps[0]);
    if (isSpread) {
      entries.Add(new(KeywordPrefix + _LOWEST, _Number(lowest)));
      entries.Add(new(KeywordPrefix + _HIGHEST, _Number(highest)));
    }

    byte[] pixels;
    var channels = bands + (isGap == null ? 0 : 1);
    if (depth == 8 && isGap == null && type == MetaRasterSampleType.Byte)
      pixels = samples;
    else {
      var (sampleSize, stride) = (depth / 8, channels * (depth / 8));
      var span = highest / 2 - lowest / 2;
      pixels = new byte[checked(count * stride)];
      for (int i = 0, from = 0, to = 0; i < count; ++i, from += bands * size, to += stride) {
        if (isGap is { } gap && gap[i])
          continue;

        for (var band = 0; band < bands; ++band) {
          var value = MetaRasterSamples.Load(samples.AsSpan(from + band * size), type);

          // Halved first, so that the span of the largest numbers stays finite.
          var sample = double.IsNaN(value) ? 0
            : !isSpread ? value
            : span > 0 ? Math.Round(Math.Clamp((value / 2 - lowest / 2) / span, 0, 1) * ushort.MaxValue) : 0;
          if (depth == 8)
            pixels[to + band] = (byte)Math.Clamp(sample, 0, 255);
          else
            BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(to + band * 2), (ushort)Math.Clamp(sample, 0, ushort.MaxValue));
        }

        if (isGap != null)
          pixels.AsSpan(to + stride - sampleSize, sampleSize).Fill(255);
      }
    }

    return new() {
      Width = width,
      Height = height,
      Format = (channels, depth) switch {
        (1, 8) => PixelFormat.Gray8,
        (2, 8) => PixelFormat.GrayAlpha16,
        (3, 8) => PixelFormat.Rgb24,
        (_, 8) => PixelFormat.Rgba32,
        (1, _) => PixelFormat.Gray16,
        (2, _) => PixelFormat.GrayAlpha32,
        (3, _) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = entries },
    };
  }

  private static RawImage _DrawIndexed(MetaRasterHeader header, byte[] samples, int width, int height, byte[] colors) {
    // A value beyond the palette is black, which takes an entry that says so.
    var largest = 0;
    foreach (var sample in samples)
      largest = Math.Max(largest, sample);

    var count = Math.Max(colors.Length / 4, largest + 1);
    var (palette, alpha) = (new byte[count * 3], new byte[count]);
    alpha.AsSpan().Fill(255);
    for (var i = 0; i < colors.Length / 4; ++i) {
      colors.AsSpan(i * 4, 3).CopyTo(palette.AsSpan(i * 3));
      alpha[i] = colors[i * 4 + 3];
    }

    if (header.NoDataOf(0) is { } gap && gap >= 0 && gap < count && double.IsInteger(gap))
      alpha[(int)gap] = 0;

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = samples,
      Palette = palette,
      PaletteCount = count,
      AlphaTable = alpha.AsSpan().ContainsAnyExcept((byte)255) ? alpha : null,
      Metadata = new() { TextEntries = _EntriesOf(header, header.NoDataOf(0)) },
    };
  }

  private static (int Depth, bool IsSpread, double Lowest, double Highest) _ScaleOf(byte[] samples, MetaRasterSampleType type, int bands, double?[] gaps) {
    switch (type) {
      case MetaRasterSampleType.Byte: return (8, false, 0, 0);
      case MetaRasterSampleType.UInt16: return (16, false, 0, 0);
    }

    var (lowest, highest, isWhole) = (double.PositiveInfinity, double.NegativeInfinity, true);
    var size = MetaRasterSamples.SizeOf(type);
    for (int at = 0, i = 0; at < samples.Length; at += size, ++i) {
      var value = MetaRasterSamples.Load(samples.AsSpan(at), type);
      if (_IsGap(value, gaps[i % bands], type))
        continue;

      isWhole &= double.IsInteger(value);
      if (!double.IsFinite(value))
        continue;

      lowest = Math.Min(lowest, value);
      highest = Math.Max(highest, value);
    }

    if (lowest > highest)
      lowest = highest = 0;

    return isWhole && lowest >= 0 && highest <= ushort.MaxValue ? (highest <= byte.MaxValue ? 8 : 16, false, 0, 0) : (16, true, lowest, highest);
  }

  /// <summary>What of the header a picture cannot show.</summary>
  private static List<TextMetadataEntry> _EntriesOf(MetaRasterHeader header, double? gap) {
    var entries = new List<TextMetadataEntry> { new(KeywordPrefix + _TYPE, header.SampleType.ToString()) };
    if (gap is { } marker)
      entries.Add(new(KeywordPrefix + _NO_DATA, _Number(marker)));
    if (header.BoundingBox is { } box)
      entries.Add(new(KeywordPrefix + _BOUNDING_BOX, string.Join(' ', box.Select(_Number))));
    if (header.Projection is { } projection)
      entries.Add(new(KeywordPrefix + _PROJECTION, projection));

    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a raster of a picture.</summary>
  public static MetaRasterFile Take(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A raster needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(KeywordPrefix, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[KeywordPrefix.Length..]] = entry.Text;

    double? Number(string name) => entries.TryGetValue(name, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    var box = entries.GetValueOrDefault(_BOUNDING_BOX)?.Split(' ').Select(static t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToArray();
    var settings = new MetaRasterSettings {
      BoundingBox = box is { Length: 4 } && Array.TrueForAll(box, double.IsFinite) ? box : null,
      Projection = entries.GetValueOrDefault(_PROJECTION),
    };

    if (image.IsIndexed && image.Format != PixelFormat.Indexed16 && _ColorsOf(image) is { } colors) {
      var indices = image.Format == PixelFormat.Indexed8 ? image.PixelData : image.EnsureIndexed(PixelFormat.Indexed8, image.Palette!, image.AlphaTable).PixelData;
      var gap = Number(_NO_DATA) is { } stated && stated >= 0 && stated < colors.Length / 4 && colors[(int)stated * 4 + 3] == 0 ? stated : (double?)null;
      return MetaRasterFile.Create(image.Width, image.Height, 1, MetaRasterSampleType.Byte, indices[..(image.Width * image.Height)], settings with { Palette = colors, NoData = gap });
    }

    var (values, bands, hasAlpha, depth) = _ValuesOf(image);
    var named = Enum.TryParse<MetaRasterSampleType>(entries.GetValueOrDefault(_TYPE), true, out var known) && Enum.IsDefined(known) ? known : (MetaRasterSampleType?)null;
    var plain = depth switch { 8 => MetaRasterSampleType.Byte, 16 => MetaRasterSampleType.UInt16, _ => MetaRasterSampleType.Float32 };
    var type = plain;
    if (depth < 32 && named is { } candidate) {
      var (least, most) = MetaRasterSamples.RangeOf(candidate);
      if (Number(_LOWEST) is { } lowest && Number(_HIGHEST) is { } highest && lowest <= highest && lowest >= least && highest <= most) {
        var full = depth == 16 ? 65535d : 255d;
        type = candidate;
        for (var i = 0; i < values.Length; ++i)
          if (!hasAlpha || i % bands != bands - 1)
            values[i] = lowest + values[i] / full * (highest - lowest);
      } else if (_Fits(values, bands, hasAlpha, depth, candidate))
        type = candidate;
    }

    // Two and four bands of bytes or words end with alpha. Everywhere else a value has to stand for what is transparent,
    // which it also may where one did before and nothing is half transparent.
    double? marker = null;
    if (hasAlpha && (type is not (MetaRasterSampleType.Byte or MetaRasterSampleType.UInt16) || Number(_NO_DATA) != null && _IsAllOrNothing(values, bands, depth))) {
      marker = _FreeValue(values, bands - 1, true, type, Number(_NO_DATA));
      if (marker == null && type is not (MetaRasterSampleType.Byte or MetaRasterSampleType.UInt16))
        type = plain;
    } else if (!hasAlpha && Number(_NO_DATA) is { } before && _FreeValue(values, bands, false, type, before) is { } free && free.Equals(before))
      marker = before;

    if (marker is { } value && hasAlpha) {
      values = _WithoutAlpha(values, bands, value);
      --bands;
    }

    var size = MetaRasterSamples.SizeOf(type);
    var samples = new byte[checked(values.Length * size)];
    for (var i = 0; i < values.Length; ++i)
      MetaRasterSamples.Store(samples.AsSpan(i * size), type, values[i]);

    return MetaRasterFile.Create(image.Width, image.Height, bands, type, samples, settings with { NoData = marker });
  }

  /// <summary>The colours of a palette picture, or <c>null</c> where it is grey and opaque.</summary>
  private static byte[]? _ColorsOf(RawImage image) {
    var (palette, alpha) = (image.Palette ?? [], image.AlphaTable ?? []);
    var count = Math.Min(Math.Min(image.PaletteCount, palette.Length / 3), 256);
    var isPlain = true;
    var result = new byte[count * 4];
    for (var i = 0; i < count; ++i) {
      palette.AsSpan(i * 3, 3).CopyTo(result.AsSpan(i * 4));
      result[i * 4 + 3] = i < alpha.Length ? alpha[i] : (byte)255;
      isPlain = isPlain && palette[i * 3] == palette[i * 3 + 1] && palette[i * 3] == palette[i * 3 + 2] && result[i * 4 + 3] == 255;
    }

    return isPlain ? null : result;
  }

  private static (double[] Values, int Bands, bool HasAlpha, int Depth) _ValuesOf(RawImage image) {
    var traits = RawPixelFormats.Get(image.Format);
    var isGray = image.IsIndexed && image.Format != PixelFormat.Indexed16 || image.Format is
      PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var hasAlpha = image.HasAlpha;
    var depth = traits.IsFloatingPoint ? 32 : traits.ComponentBitDepth > 8 && !image.IsIndexed ? 16 : 8;
    var bands = (isGray ? 1 : 3) + (hasAlpha ? 1 : 0);
    var pixels = image.EnsureFormat((bands, depth) switch {
      (1, 8) => PixelFormat.Gray8,
      (2, 8) => PixelFormat.GrayAlpha16,
      (3, 8) => PixelFormat.Rgb24,
      (4, 8) => PixelFormat.Rgba32,
      (1, 16) => PixelFormat.Gray16,
      (2, 16) => PixelFormat.GrayAlpha32,
      (3, 16) => PixelFormat.Rgb48,
      (4, 16) => PixelFormat.Rgba64,
      (1, _) => PixelFormat.GrayF32,
      (2, _) => PixelFormat.GrayAlphaF32,
      (3, _) => PixelFormat.RgbF32,
      _ => PixelFormat.RgbaF32,
    }).PixelData;

    var values = new double[checked(image.Width * image.Height * bands)];
    for (var i = 0; i < values.Length; ++i)
      values[i] = depth switch {
        8 => pixels[i],
        16 => BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(i * 2)),
        _ => BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(i * 4)),
      };

    return (values, bands, hasAlpha, depth);
  }

  /// <summary>Whether a type holds every sample and still shows how deep the picture is.</summary>
  private static bool _Fits(double[] values, int bands, bool hasAlpha, int depth, MetaRasterSampleType type) {
    var largest = 0d;
    for (var i = 0; i < values.Length; ++i)
      if (!hasAlpha || i % bands != bands - 1 && values[i / bands * bands + bands - 1] != 0)
        largest = Math.Max(largest, values[i]);

    return largest <= MetaRasterSamples.RangeOf(type).Highest && type switch {
      MetaRasterSampleType.Byte => depth == 8,
      MetaRasterSampleType.UInt16 => depth == 16,
      _ => depth == 8 || largest > byte.MaxValue,
    };
  }

  private static bool _IsAllOrNothing(double[] values, int bands, int depth) {
    var full = depth == 16 ? 65535 : 255;
    for (var i = bands - 1; i < values.Length; i += bands)
      if (values[i] != 0 && values[i] != full)
        return false;

    return true;
  }

  /// <summary>Finds a value no opaque pixel has in all of its bands.</summary>
  /// <param name="values">The samples.</param>
  /// <param name="colors">Samples a pixel without its alpha.</param>
  /// <param name="hasAlpha">Whether alpha follows them.</param>
  /// <param name="type">What the samples will be stored as.</param>
  /// <param name="known">The value that stood for no data before.</param>
  private static double? _FreeValue(double[] values, int colors, bool hasAlpha, MetaRasterSampleType type, double? known) {
    var step = hasAlpha ? colors + 1 : colors;
    var taken = new HashSet<double>();
    Span<byte> stored = stackalloc byte[8];
    for (var i = 0; i + step <= values.Length; i += step) {
      if (hasAlpha && values[i + colors] == 0)
        continue;

      var isUniform = true;
      for (var c = 1; c < colors; ++c)
        isUniform = isUniform && values[i + c] == values[i];

      if (!isUniform)
        continue;

      MetaRasterSamples.Store(stored, type, values[i]);
      taken.Add(MetaRasterSamples.Load(stored, type));
    }

    var (lowest, highest) = MetaRasterSamples.RangeOf(type);
    bool IsFree(double value) => double.IsNaN(value) ? MetaRasterSamples.IsFraction(type)
      : value >= lowest && value <= highest && (MetaRasterSamples.IsFraction(type) || double.IsInteger(value)) && !taken.Contains(value) && !taken.Contains((float)value);

    foreach (var value in (double[])[known ?? -9999, -9999, lowest, highest, 0])
      if (IsFree(value))
        return value;

    for (var i = 1; i <= taken.Count; ++i)
      if (IsFree(Math.Max(lowest, -16777216) + i))
        return Math.Max(lowest, -16777216) + i;

    return null;
  }

  private static double[] _WithoutAlpha(double[] values, int bands, double marker) {
    var colors = bands - 1;
    var result = new double[values.Length / bands * colors];
    for (int from = 0, to = 0; from < values.Length; from += bands, to += colors)
      for (var c = 0; c < colors; ++c)
        result[to + c] = values[from + colors] == 0 ? marker : values[from + c];

    return result;
  }
}
