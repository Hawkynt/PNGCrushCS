using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using FileFormat.Core;

namespace FileFormat.Codecs.Samples;

/// <summary>How a measurement is stored: the sample types of electron-microscope and camera files.</summary>
internal enum MeasuredSampleType {
  Byte,
  SByte,
  Int16,
  UInt16,
  Int32,
  UInt32,
  Float32,
  Float64,
  Int64,

  /// <summary>Two signed 16-bit numbers, the real part first.</summary>
  ComplexInt16,

  /// <summary>Two 32-bit floating-point numbers, the real part first.</summary>
  ComplexFloat32,

  /// <summary>Two 64-bit floating-point numbers, the real part first.</summary>
  ComplexFloat64,
}

/// <summary>
/// Turns measurements into grey pictures and pictures back into measurements, the same way for every
/// scientific format that holds numbers rather than brightnesses.
/// </summary>
/// <remarks>
/// Unsigned bytes and unsigned words are shown as they are. Other numbers are shown as they are too when the whole
/// volume holds only whole numbers between 0 and 255 (as bytes) or 0 and 65535 (as words). Anything else is spread
/// over sixteen bits between the lowest and the highest number of the whole volume, so that slices can be compared;
/// complex numbers by their magnitude. The picture carries the type and, where they were spread, the range as text,
/// so a picture saved as a 16-bit PNG can be turned back into the numbers it came from.
/// </remarks>
internal static class MeasuredSamples {

  /// <summary>How many bytes one sample takes.</summary>
  public static int SizeOf(MeasuredSampleType type) => type switch {
    MeasuredSampleType.Byte or MeasuredSampleType.SByte => 1,
    MeasuredSampleType.Int16 or MeasuredSampleType.UInt16 => 2,
    MeasuredSampleType.Int32 or MeasuredSampleType.UInt32 or MeasuredSampleType.Float32 or MeasuredSampleType.ComplexInt16 => 4,
    MeasuredSampleType.Float64 or MeasuredSampleType.Int64 or MeasuredSampleType.ComplexFloat32 => 8,
    MeasuredSampleType.ComplexFloat64 => 16,
    _ => throw new ArgumentOutOfRangeException(nameof(type)),
  };

  /// <summary>Whether the type holds two numbers per sample.</summary>
  public static bool IsComplex(MeasuredSampleType type) => type is MeasuredSampleType.ComplexInt16 or MeasuredSampleType.ComplexFloat32 or MeasuredSampleType.ComplexFloat64;

  /// <summary>The number a sample holds; of a complex one its magnitude.</summary>
  public static double Value(ReadOnlySpan<byte> sample, MeasuredSampleType type, bool bigEndian) => type switch {
    MeasuredSampleType.Byte => sample[0],
    MeasuredSampleType.SByte => (sbyte)sample[0],
    MeasuredSampleType.Int16 => bigEndian ? BinaryPrimitives.ReadInt16BigEndian(sample) : BinaryPrimitives.ReadInt16LittleEndian(sample),
    MeasuredSampleType.UInt16 => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(sample) : BinaryPrimitives.ReadUInt16LittleEndian(sample),
    MeasuredSampleType.Int32 => bigEndian ? BinaryPrimitives.ReadInt32BigEndian(sample) : BinaryPrimitives.ReadInt32LittleEndian(sample),
    MeasuredSampleType.UInt32 => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(sample) : BinaryPrimitives.ReadUInt32LittleEndian(sample),
    MeasuredSampleType.Float32 => _Single(sample, bigEndian),
    MeasuredSampleType.Float64 => _Double(sample, bigEndian),
    MeasuredSampleType.Int64 => bigEndian ? BinaryPrimitives.ReadInt64BigEndian(sample) : BinaryPrimitives.ReadInt64LittleEndian(sample),
    MeasuredSampleType.ComplexInt16 => double.Hypot(Value(sample, MeasuredSampleType.Int16, bigEndian), Value(sample[2..], MeasuredSampleType.Int16, bigEndian)),
    MeasuredSampleType.ComplexFloat32 => double.Hypot(_Single(sample, bigEndian), _Single(sample[4..], bigEndian)),
    MeasuredSampleType.ComplexFloat64 => double.Hypot(_Double(sample, bigEndian), _Double(sample[8..], bigEndian)),
    _ => throw new ArgumentOutOfRangeException(nameof(type)),
  };

  private static double _Single(ReadOnlySpan<byte> sample, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadSingleBigEndian(sample) : BinaryPrimitives.ReadSingleLittleEndian(sample);

  private static double _Double(ReadOnlySpan<byte> sample, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadDoubleBigEndian(sample) : BinaryPrimitives.ReadDoubleLittleEndian(sample);

  /// <summary>Stores a number as a sample, rounded and held to what the type can hold; complex ones get it as their real part.</summary>
  public static void Write(Span<byte> target, MeasuredSampleType type, bool bigEndian, double value) {
    switch (type) {
      case MeasuredSampleType.Byte: target[0] = (byte)_Whole(value, byte.MinValue, byte.MaxValue); break;
      case MeasuredSampleType.SByte: target[0] = (byte)(sbyte)_Whole(value, sbyte.MinValue, sbyte.MaxValue); break;
      case MeasuredSampleType.Int16:
        var s = (short)_Whole(value, short.MinValue, short.MaxValue);
        if (bigEndian) BinaryPrimitives.WriteInt16BigEndian(target, s); else BinaryPrimitives.WriteInt16LittleEndian(target, s);
        break;
      case MeasuredSampleType.UInt16:
        var u = (ushort)_Whole(value, ushort.MinValue, ushort.MaxValue);
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(target, u); else BinaryPrimitives.WriteUInt16LittleEndian(target, u);
        break;
      case MeasuredSampleType.Int32:
        var i = (int)_Whole(value, int.MinValue, int.MaxValue);
        if (bigEndian) BinaryPrimitives.WriteInt32BigEndian(target, i); else BinaryPrimitives.WriteInt32LittleEndian(target, i);
        break;
      case MeasuredSampleType.UInt32:
        var w = (uint)_Whole(value, uint.MinValue, uint.MaxValue);
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(target, w); else BinaryPrimitives.WriteUInt32LittleEndian(target, w);
        break;
      case MeasuredSampleType.Int64:
        var l = (long)_Whole(value, long.MinValue, 9.223372036854774784E+18);
        if (bigEndian) BinaryPrimitives.WriteInt64BigEndian(target, l); else BinaryPrimitives.WriteInt64LittleEndian(target, l);
        break;
      case MeasuredSampleType.Float32 or MeasuredSampleType.ComplexFloat32:
        target[..SizeOf(type)].Clear();
        if (bigEndian) BinaryPrimitives.WriteSingleBigEndian(target, (float)value); else BinaryPrimitives.WriteSingleLittleEndian(target, (float)value);
        break;
      case MeasuredSampleType.Float64 or MeasuredSampleType.ComplexFloat64:
        target[..SizeOf(type)].Clear();
        if (bigEndian) BinaryPrimitives.WriteDoubleBigEndian(target, value); else BinaryPrimitives.WriteDoubleLittleEndian(target, value);
        break;
      case MeasuredSampleType.ComplexInt16:
        target[..4].Clear();
        Write(target, MeasuredSampleType.Int16, bigEndian, value);
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(type));
    }
  }

  private static double _Whole(double value, double lowest, double highest) => double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value), lowest, highest);

  /// <summary>How the numbers of a whole volume become grey samples.</summary>
  /// <param name="Depth">8 or 16: how deep the picture is.</param>
  /// <param name="IsSpread">Whether the numbers were spread between <paramref name="Lowest"/> and <paramref name="Highest"/>.</param>
  public sealed record Scale(int Depth, bool IsSpread, double Lowest, double Highest) {

    /// <summary>The grey sample for a number. What is no number has none and is black.</summary>
    public ushort Sample(double value)
      => !this.IsSpread ? (ushort)Math.Clamp(value, 0, ushort.MaxValue)
        : double.IsNaN(value) || this.Highest <= this.Lowest ? (ushort)0
        : (ushort)Math.Round(Math.Clamp((value - this.Lowest) / (this.Highest - this.Lowest), 0, 1) * ushort.MaxValue);
  }

  /// <summary>Looks at every sample of a volume to find how it is best shown.</summary>
  public static Scale Measure(ReadOnlySpan<byte> samples, MeasuredSampleType type, bool bigEndian) => Measure([samples.ToArray()], type, bigEndian);

  /// <summary>Looks at every sample of a volume kept in parts, all of them together, to find how it is best shown.</summary>
  public static Scale Measure(IReadOnlyList<byte[]> parts, MeasuredSampleType type, bool bigEndian) {
    switch (type) {
      case MeasuredSampleType.Byte: return new(8, false, 0, 0);
      case MeasuredSampleType.UInt16: return new(16, false, 0, 0);
    }

    var size = SizeOf(type);
    var lowest = double.PositiveInfinity;
    var highest = double.NegativeInfinity;
    var isWhole = true;
    foreach (var part in parts)
      for (var at = 0; at <= part.Length - size; at += size) {
        var value = Value(part.AsSpan(at), type, bigEndian);
        if (!double.IsFinite(value)) {
          isWhole = false;
          continue;
        }

        isWhole &= value == Math.Floor(value);
        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }

    if (lowest > highest)
      lowest = highest = 0;

    if (isWhole && lowest >= 0 && highest <= byte.MaxValue)
      return new(8, false, 0, 0);

    return isWhole && lowest >= 0 && highest <= ushort.MaxValue ? new(16, false, 0, 0) : new(16, true, lowest, highest);
  }

  /// <summary>Draws one plane of samples.</summary>
  /// <param name="plane">The samples of the plane, row after row.</param>
  /// <param name="prefix">What the text entries the picture carries start with, e.g. <c>SPIDER.</c>.</param>
  public static RawImage Picture(ReadOnlySpan<byte> plane, int width, int height, MeasuredSampleType type, bool bigEndian, Scale scale, string prefix) {
    var count = checked(width * height);
    var size = SizeOf(type);
    var entries = new List<TextMetadataEntry> { new(prefix + "DataType", type.ToString()) };
    if (scale.IsSpread) {
      entries.Add(new(prefix + "Lowest", scale.Lowest.ToString("R", CultureInfo.InvariantCulture)));
      entries.Add(new(prefix + "Highest", scale.Highest.ToString("R", CultureInfo.InvariantCulture)));
    }

    byte[] pixels;
    if (scale.Depth == 8) {
      pixels = new byte[count];
      for (var i = 0; i < count; ++i)
        pixels[i] = (byte)scale.Sample(Value(plane[(i * size)..], type, bigEndian));
    } else {
      pixels = new byte[checked(count * 2)];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), scale.Sample(Value(plane[(i * size)..], type, bigEndian)));
    }

    return new() {
      Width = width,
      Height = height,
      Format = scale.Depth == 8 ? PixelFormat.Gray8 : PixelFormat.Gray16,
      PixelData = pixels,
      Metadata = new() { TextEntries = entries },
    };
  }

  /// <summary>Turns a picture into samples of a type the format can store.</summary>
  /// <param name="image">The picture; colours become grey.</param>
  /// <param name="prefix">What the text entries that came with a picture of this format start with.</param>
  /// <param name="canStore">Which types the format can store.</param>
  /// <param name="forBytes">The type 8-bit pictures become.</param>
  /// <param name="forWords">The type deeper pictures become.</param>
  /// <param name="forFractions">The type pictures of floating-point samples become.</param>
  public static (MeasuredSampleType Type, byte[] Samples) FromPicture(
    RawImage image, string prefix, Func<MeasuredSampleType, bool> canStore,
    MeasuredSampleType forBytes, MeasuredSampleType forWords, MeasuredSampleType forFractions, bool bigEndian) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A picture of at least one pixel is needed.", nameof(image));

    var count = checked(image.Width * image.Height);
    if (image.IsFloatingPoint) {
      var floats = image.EnsureFormat(PixelFormat.GrayF32).PixelData;
      return _Fill(forFractions, count, bigEndian, i => BinaryPrimitives.ReadSingleLittleEndian(floats.AsSpan(i * 4)));
    }

    MeasuredSampleType? hinted = null;
    double? lowest = null;
    double? highest = null;
    foreach (var (keyword, text, _, _, _) in image.Metadata?.TextEntries ?? [])
      if (keyword.Equals(prefix + "DataType", StringComparison.OrdinalIgnoreCase))
        hinted = Enum.TryParse<MeasuredSampleType>(text, out var t) && canStore(t) ? t : null;
      else if (keyword.Equals(prefix + "Lowest", StringComparison.OrdinalIgnoreCase))
        lowest = _Number(text);
      else if (keyword.Equals(prefix + "Highest", StringComparison.OrdinalIgnoreCase))
        highest = _Number(text);

    // A complex number shows only its magnitude, which is a number like any other.
    if (hinted is { } h && IsComplex(h))
      hinted = canStore(MeasuredSampleType.Float32) ? MeasuredSampleType.Float32 : null;

    var isDeep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    if (hinted is { } spreadType && lowest is { } lo && highest is { } hi && lo <= hi) {
      var words = image.EnsureFormat(PixelFormat.Gray16).PixelData;
      return _Fill(spreadType, count, bigEndian, i => lo + BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)) / (double)ushort.MaxValue * (hi - lo));
    }

    if (!isDeep) {
      var bytes = image.EnsureFormat(PixelFormat.Gray8).PixelData;
      return _Fill(hinted ?? forBytes, count, bigEndian, i => bytes[i]);
    }

    var gray = image.EnsureFormat(PixelFormat.Gray16).PixelData;
    var type = forWords;
    if (hinted is { } wholeType && _Holds(wholeType, gray, count))
      type = wholeType;

    return _Fill(type, count, bigEndian, i => BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(i * 2)));
  }

  /// <summary>Whether every word of a picture fits the type.</summary>
  private static bool _Holds(MeasuredSampleType type, byte[] words, int count) {
    int limit = type switch {
      MeasuredSampleType.Byte => byte.MaxValue,
      MeasuredSampleType.SByte => sbyte.MaxValue,
      MeasuredSampleType.Int16 => short.MaxValue,
      _ => ushort.MaxValue,
    };
    for (var i = 0; i < count; ++i)
      if (BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)) > limit)
        return false;

    return true;
  }

  private static (MeasuredSampleType, byte[]) _Fill(MeasuredSampleType type, int count, bool bigEndian, Func<int, double> value) {
    var size = SizeOf(type);
    var samples = new byte[checked(count * size)];
    for (var i = 0; i < count; ++i)
      Write(samples.AsSpan(i * size), type, bigEndian, value(i));

    return (type, samples);
  }

  private static double? _Number(string text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
