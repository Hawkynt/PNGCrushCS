using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using FileFormat.Core;

namespace FileFormat.Pds4;

/// <summary>Draws arrays as pictures, and makes arrays of pictures.</summary>
internal static class Pds4Picture {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "PDS4.";

  private const string _TYPE = "DataType";
  private const string _SCALE = "ScalingFactor";
  private const string _OFFSET = "ValueOffset";
  private const string _UNIT = "Unit";
  private const string _MISSING = "MissingConstant";
  private const string _LOWEST = "LowestValue";
  private const string _HIGHEST = "HighestValue";
  private const string _SIZE = "Size";
  private const string _IDENTIFIER = "Identifier";
  private const string _LABEL = "Label";

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>The three bands of an array that are its colours, or <c>null</c> where it is no colour image.</summary>
  /// <remarks>Three moments of a movie or three lines of a spectrum are no colours unless the label says so.</remarks>
  private static int[]? _ColorsOf(Pds4Array array)
    => array.ColorBands is var (red, green, blue) ? [red, green, blue]
      : array is { Bands: 3, HasNamedBands: true, Kind: not ("Array_3D_Spectrum" or "Array_3D_Movie") } ? [0, 1, 2]
      : null;

  /// <summary>How many pictures an array makes.</summary>
  public static int CountOf(Pds4Array array) => _ColorsOf(array) == null ? array.Bands : array.Bands == 3 ? 1 : checked(array.Bands + 1);

  /// <summary>The bands that make a picture of an array: one or three.</summary>
  public static int[] BandsOf(Pds4Array array, int index)
    => _ColorsOf(array) is not { } colors ? [index] : index == 0 ? colors : [index - 1];

  /// <summary>Draws one band in grey or three in colour. A pixel is transparent when none of them has data.</summary>
  public static RawImage Draw(Pds4Array array, int index, XDocument label) {
    var bands = Array.ConvertAll(BandsOf(array, index), array.ReadForDrawing);
    var count = array.Width * array.Height;
    var isEight = array.IsPlainBytes;
    var (lowest, highest, isWhole) = (double.PositiveInfinity, double.NegativeInfinity, true);
    foreach (var (numbers, kinds) in bands)
      for (var i = 0; i < count; ++i) {
        if (kinds[i] != Pds4SpecialConstant.None)
          continue;

        var value = numbers[i] = numbers[i] * array.ScalingFactor + array.ValueOffset;
        if (double.IsNaN(value)) {
          kinds[i] = Pds4SpecialConstant.Missing;
          continue;
        }

        isWhole &= double.IsInteger(value);
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }

    if (lowest > highest)
      lowest = highest = 0;

    var isDirect = isEight || isWhole && lowest >= 0 && highest <= ushort.MaxValue;
    var isGap = new bool[count];
    for (var i = 0; i < count; ++i)
      isGap[i] = Array.TrueForAll(bands, b => _IsGap(b.Kinds[i]));

    var hasGaps = Array.IndexOf(isGap, true) >= 0;
    var sampleSize = isEight ? 1 : 2;
    var stride = (bands.Length + (hasGaps ? 1 : 0)) * sampleSize;
    var pixels = new byte[checked(count * stride)];

    // Halved first, so that the span of the largest numbers stays finite.
    var span = highest / 2 - lowest / 2;
    for (int i = 0, at = 0; i < count; ++i, at += stride) {
      if (isGap[i])
        continue;

      for (var b = 0; b < bands.Length; ++b) {
        var value = bands[b].Numbers[i];
        var kind = bands[b].Kinds[i];
        if (isEight) {
          pixels[at + b] = kind == Pds4SpecialConstant.None ? (byte)value : _IsHigh(kind) ? byte.MaxValue : (byte)0;
          continue;
        }

        var share = kind != Pds4SpecialConstant.None ? _IsHigh(kind) ? 1 : 0
          : isDirect ? value / ushort.MaxValue
          : span > 0 ? (value / 2 - lowest / 2) / span
          : double.IsPositiveInfinity(value) ? 1 : 0;
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at + b * 2), (ushort)Math.Round(Math.Clamp(share, 0, 1) * ushort.MaxValue));
      }

      if (hasGaps)
        pixels.AsSpan(at + stride - sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = array.Width,
      Height = array.Height,
      Format = (bands.Length, isEight, hasGaps) switch {
        (1, true, false) => PixelFormat.Gray8,
        (1, true, true) => PixelFormat.GrayAlpha16,
        (1, false, false) => PixelFormat.Gray16,
        (1, false, true) => PixelFormat.GrayAlpha32,
        (_, true, false) => PixelFormat.Rgb24,
        (_, true, true) => PixelFormat.Rgba32,
        (_, false, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = _TextEntries(array, isDirect ? null : (lowest, highest), label) },
    };
  }

  private static bool _IsHigh(Pds4SpecialConstant kind) => kind is Pds4SpecialConstant.Saturated or Pds4SpecialConstant.HighInstrumentSaturation or Pds4SpecialConstant.HighRepresentationSaturation;

  private static bool _IsGap(Pds4SpecialConstant kind) => kind is >= Pds4SpecialConstant.Missing and <= Pds4SpecialConstant.NotApplicable;

  /// <summary>What a picture cannot show, as keyword-tagged text a writer of any format can keep.</summary>
  /// <param name="array">The array the picture was drawn from.</param>
  /// <param name="range">What the values were spread between, or <c>null</c> where they were not.</param>
  /// <param name="label">The label.</param>
  private static List<TextMetadataEntry> _TextEntries(Pds4Array array, (double Lowest, double Highest)? range, XDocument label) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(_KEYWORD_PREFIX + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    // The absolute value of a complex number does not lead back to it.
    if (!Pds4Elements.IsComplex(array.DataType)) {
      Add(_TYPE, array.DataType);
      Add(_SCALE, array.ScalingFactor);
      Add(_OFFSET, array.ValueOffset);
      Add(_MISSING, array.MissingConstant);
      if (range is var (lowest, highest)) {
        Add(_LOWEST, lowest);
        Add(_HIGHEST, highest);
      }
    }

    Add(_UNIT, array.Unit);
    Add(_SIZE, _SizeText(array.Width, array.Height));
    Add(_IDENTIFIER, array.LocalIdentifier);
    Add(_LABEL, label);
    return entries;
  }

  private static string _SizeText(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a product of a picture.</summary>
  public static Pds4File ToProduct(RawImage image, string dataFileName) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A PDS4 product needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    var (channels, depth) = _Channels(image);
    var restored = _Restored(channels, depth, entries);
    var (type, scale, offset, missing, elements) = restored ?? _Plain(channels, depth);

    // The description of a map and of a camera holds for a picture of the same size only.
    var label = entries.GetValueOrDefault(_SIZE) == _SizeText(image.Width, image.Height) ? entries.GetValueOrDefault(_LABEL) : null;
    var identifier = label != null && entries.GetValueOrDefault(_IDENTIFIER) is { } known && !string.IsNullOrWhiteSpace(known) ? known : "image";
    return Pds4File.Create(
      image.Width, image.Height, elements, type, scale, offset, missing, restored != null ? entries.GetValueOrDefault(_UNIT) : null,
      dataFileName: dataFileName, label: label, identifier: identifier);
  }

  /// <summary>A picture's samples by channel, NaN where it is fully transparent, and how many bits a sample has: 8, 16 or 32.</summary>
  private static (double[][] Channels, int Depth) _Channels(RawImage image) {
    var traits = RawPixelFormats.Get(image.Format);
    var isGray = image.IsIndexed && image.Format != PixelFormat.Indexed16 && _IsGrayPalette(image) || image.Format is
      PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var hasAlpha = image.HasAlpha;
    var depth = traits.IsFloatingPoint ? 32 : traits.ComponentBitDepth > 8 && !image.IsIndexed ? 16 : 8;
    var pixels = image.EnsureFormat((isGray, hasAlpha, depth) switch {
      (true, false, 8) => PixelFormat.Gray8,
      (true, false, 16) => PixelFormat.Gray16,
      (true, false, _) => PixelFormat.GrayF32,
      (true, true, 8) => PixelFormat.GrayAlpha16,
      (true, true, 16) => PixelFormat.GrayAlpha32,
      (true, true, _) => PixelFormat.GrayAlphaF32,
      (false, false, 8) => PixelFormat.Rgb24,
      (false, false, 16) => PixelFormat.Rgb48,
      (false, false, _) => PixelFormat.RgbF32,
      (false, true, 8) => PixelFormat.Rgba32,
      (false, true, 16) => PixelFormat.Rgba64,
      _ => PixelFormat.RgbaF32,
    }).PixelData;

    double Sample(int index) => depth switch {
      8 => pixels[index],
      16 => BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(index * 2)),
      _ => BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(index * 4)),
    };

    var count = image.Width * image.Height;
    var channels = new double[isGray ? 1 : 3][];
    var stride = channels.Length + (hasAlpha ? 1 : 0);
    for (var c = 0; c < channels.Length; ++c) {
      var channel = channels[c] = new double[count];
      for (var i = 0; i < count; ++i)
        channel[i] = hasAlpha && Sample(i * stride + stride - 1) == 0 ? double.NaN : Sample(i * stride + c);
    }

    return (channels, depth);
  }

  private static bool _IsGrayPalette(RawImage image) {
    var palette = image.Palette ?? [];
    for (var i = 0; i + 2 < palette.Length && i < image.PaletteCount * 3; i += 3)
      if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
        return false;

    return true;
  }

  private static bool _HasGaps(double[][] channels) => Array.Exists(channels, static c => Array.Exists(c, double.IsNaN));

  /// <summary>Chooses the type with as many bits as the picture has, or the next larger one where no number is left to stand for no data.</summary>
  private static (Pds4DataType Type, double Scale, double Offset, double? Missing, double[][] Elements) _Plain(double[][] channels, int depth) {
    // Bytes in a larger type stand for the grey of sixteen bits they are, so that white stays white.
    var (type, larger, scale) = depth switch {
      8 => (Pds4DataType.UnsignedByte, Pds4DataType.SignedLSB2, 257),
      16 => (Pds4DataType.UnsignedLSB2, Pds4DataType.SignedLSB4, 1),
      _ => (Pds4DataType.IEEE754LSBSingle, Pds4DataType.IEEE754LSBSingle, 1),
    };
    if (!_HasGaps(channels))
      return (type, 1, 0, null, channels);

    var missing = Pds4Elements.UnusedOf(type, channels);
    return missing != null ? (type, 1, 0, missing, channels) : (larger, scale, 0, Pds4Elements.UnusedOf(larger, channels), channels);
  }

  /// <summary>Brings back the elements of an array that was turned into a picture, or returns <c>null</c> where the picture is none of one any more.</summary>
  private static (Pds4DataType Type, double Scale, double Offset, double? Missing, double[][] Elements)? _Restored(double[][] channels, int depth, Dictionary<string, string> entries) {
    double? Number(string key) => Pds4Elements.NumberOf(entries.GetValueOrDefault(key)) is { } number && double.IsFinite(number) ? number : null;
    if (depth == 32 || !Enum.TryParse(entries.GetValueOrDefault(_TYPE), out Pds4DataType type) || !Enum.IsDefined(type) || Pds4Elements.IsComplex(type)
        || Number(_SCALE) is not { } scale || Number(_OFFSET) is not { } offset || scale == 0)
      return null;

    var isSpread = false;
    var (from, to) = (0d, 0d);
    if (Number(_LOWEST) is { } lowest && Number(_HIGHEST) is { } highest)
      (isSpread, from, to) = (lowest <= highest, lowest, highest);
    else if (depth == 8 != (type == Pds4DataType.UnsignedByte && scale == 1 && offset == 0))
      return null;

    var full = depth == 16 ? 65535d : 255d;
    var elements = new double[channels.Length][];
    for (var c = 0; c < channels.Length; ++c) {
      var channel = elements[c] = new double[channels[c].Length];
      for (var i = 0; i < channel.Length; ++i) {
        var value = channels[c][i];
        if (isSpread)
          value = from * (1 - value / full) + to * (value / full);

        var element = (value - offset) / scale;
        if (Pds4Elements.IsWhole(type)) {
          var whole = Math.Round(element);

          // A value between two elements was not in the array.
          if (!isSpread && Math.Abs(whole - element) > 1e-6)
            return null;

          element = whole;
        } else if (Pds4Elements.SizeOf(type) == 4)
          element = (float)element;

        if (!double.IsNaN(element) && !Pds4Elements.Fits(type, element))
          return null;

        channel[i] = element;
      }
    }

    if (!_HasGaps(elements))
      return (type, scale, offset, null, elements);

    // What stood for no data goes on doing so, unless a measurement has that number now.
    var text = entries.GetValueOrDefault(_MISSING);
    var missing = text == null ? null : Pds4Elements.IsWhole(type) ? (double?)Pds4Elements.WholeOf(text, type) : Pds4Elements.FractionOf(text, type);
    if (missing is not { } number || !Pds4Elements.Fits(type, number) || Array.Exists(elements, e => Array.IndexOf(e, number) >= 0 && !double.IsNaN(number)))
      missing = Pds4Elements.UnusedOf(type, elements);

    return missing != null ? (type, scale, offset, missing, elements) : null;
  }
}
