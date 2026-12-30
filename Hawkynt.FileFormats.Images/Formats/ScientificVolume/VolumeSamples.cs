using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using FileFormat.Core;

namespace FileFormat.ScientificVolume;

/// <summary>Reads and writes the numbers of measured volumes and turns their slices into pictures and back.</summary>
/// <remarks>
/// The numbers are measurements, not brightnesses, so a picture is one way of looking at them. Unsigned bytes and
/// unsigned words are shown as they are, and so are other whole numbers where all of the volume lies between 0 and
/// 65535. Anything else is spread over sixteen bits between the lowest and the highest number of the whole volume,
/// so that slices can be compared; complex numbers by their magnitude. The type and the range then go along as text
/// entries, so a slice that went out as a 16-bit PNG comes back with the numbers it had.
/// </remarks>
public static class VolumeSamples {

  /// <summary>How many bytes a number takes; a bit takes none of its own.</summary>
  public static int BytesPer(VolumeSampleType type) => type switch {
    VolumeSampleType.Bit => 0,
    VolumeSampleType.Int8 or VolumeSampleType.UInt8 => 1,
    VolumeSampleType.Int16 or VolumeSampleType.UInt16 => 2,
    VolumeSampleType.Int32 or VolumeSampleType.UInt32 or VolumeSampleType.Float32 => 4,
    VolumeSampleType.Int64 or VolumeSampleType.UInt64 or VolumeSampleType.Float64 or VolumeSampleType.ComplexFloat32 => 8,
    VolumeSampleType.ComplexFloat64 => 16,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  /// <summary>How many bytes <paramref name="count"/> numbers take, bits rounded up to whole bytes.</summary>
  public static long BytesFor(VolumeSampleType type, long count) => type == VolumeSampleType.Bit ? (count + 7) / 8 : checked(count * BytesPer(type));

  /// <summary>Whether the type holds whole numbers.</summary>
  public static bool IsInteger(VolumeSampleType type) => type is not (VolumeSampleType.Float32 or VolumeSampleType.Float64 or VolumeSampleType.ComplexFloat32 or VolumeSampleType.ComplexFloat64);

  /// <summary>Whether the type holds a real and an imaginary part.</summary>
  public static bool IsComplex(VolumeSampleType type) => type is VolumeSampleType.ComplexFloat32 or VolumeSampleType.ComplexFloat64;

  /// <summary>The number at an index; of a complex one its magnitude.</summary>
  /// <param name="data">The numbers.</param>
  /// <param name="index">Which number, counted from 0.</param>
  /// <param name="type">What they are stored as.</param>
  /// <param name="isBigEndian">Whether the most significant byte comes first.</param>
  /// <param name="isBitMsbFirst">Whether the first of eight bits is the most significant one of its byte.</param>
  public static double Read(ReadOnlySpan<byte> data, long index, VolumeSampleType type, bool isBigEndian, bool isBitMsbFirst = false) {
    if (type == VolumeSampleType.Bit) {
      var bit = (int)(index & 7);
      return data[(int)(index >> 3)] >> (isBitMsbFirst ? 7 - bit : bit) & 1;
    }

    var size = BytesPer(type);
    var at = data.Slice(checked((int)(index * size)), size);
    return type switch {
      VolumeSampleType.Int8 => (sbyte)at[0],
      VolumeSampleType.UInt8 => at[0],
      VolumeSampleType.Int16 => isBigEndian ? BinaryPrimitives.ReadInt16BigEndian(at) : BinaryPrimitives.ReadInt16LittleEndian(at),
      VolumeSampleType.UInt16 => isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at),
      VolumeSampleType.Int32 => isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(at) : BinaryPrimitives.ReadInt32LittleEndian(at),
      VolumeSampleType.UInt32 => isBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at),
      VolumeSampleType.Int64 => isBigEndian ? BinaryPrimitives.ReadInt64BigEndian(at) : BinaryPrimitives.ReadInt64LittleEndian(at),
      VolumeSampleType.UInt64 => isBigEndian ? BinaryPrimitives.ReadUInt64BigEndian(at) : BinaryPrimitives.ReadUInt64LittleEndian(at),
      VolumeSampleType.Float32 => isBigEndian ? BinaryPrimitives.ReadSingleBigEndian(at) : BinaryPrimitives.ReadSingleLittleEndian(at),
      VolumeSampleType.Float64 => isBigEndian ? BinaryPrimitives.ReadDoubleBigEndian(at) : BinaryPrimitives.ReadDoubleLittleEndian(at),
      VolumeSampleType.ComplexFloat32 => isBigEndian
        ? double.Hypot(BinaryPrimitives.ReadSingleBigEndian(at), BinaryPrimitives.ReadSingleBigEndian(at[4..]))
        : double.Hypot(BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..])),
      _ => isBigEndian
        ? double.Hypot(BinaryPrimitives.ReadDoubleBigEndian(at), BinaryPrimitives.ReadDoubleBigEndian(at[8..]))
        : double.Hypot(BinaryPrimitives.ReadDoubleLittleEndian(at), BinaryPrimitives.ReadDoubleLittleEndian(at[8..])),
    };
  }

  /// <summary>The real and the imaginary part of a complex number at an index; of any other number the number and 0.</summary>
  public static (double Real, double Imaginary) ReadComplex(ReadOnlySpan<byte> data, long index, VolumeSampleType type, bool isBigEndian) {
    if (!IsComplex(type))
      return (Read(data, index, type, isBigEndian), 0);

    var half = BytesPer(type) / 2;
    var at = data.Slice(checked((int)(index * half * 2)), half * 2);
    return half == 4
      ? isBigEndian ? (BinaryPrimitives.ReadSingleBigEndian(at), BinaryPrimitives.ReadSingleBigEndian(at[4..])) : (BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..]))
      : isBigEndian ? (BinaryPrimitives.ReadDoubleBigEndian(at), BinaryPrimitives.ReadDoubleBigEndian(at[8..])) : (BinaryPrimitives.ReadDoubleLittleEndian(at), BinaryPrimitives.ReadDoubleLittleEndian(at[8..]));
  }

  /// <summary>Stores a number at an index, rounded and clamped to what the type holds; a complex one as its real part.</summary>
  public static void Write(Span<byte> data, long index, VolumeSampleType type, bool isBigEndian, double value, bool isBitMsbFirst = false) {
    if (type == VolumeSampleType.Bit) {
      var bit = (int)(index & 7);
      var mask = (byte)(1 << (isBitMsbFirst ? 7 - bit : bit));
      ref var target = ref data[(int)(index >> 3)];
      target = value >= 0.5 ? (byte)(target | mask) : (byte)(target & ~mask);
      return;
    }

    var size = BytesPer(type);
    var at = data.Slice(checked((int)(index * size)), size);
    double Whole(double low, double high) => double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value), low, high);
    switch (type) {
      case VolumeSampleType.Int8: at[0] = (byte)(sbyte)Whole(sbyte.MinValue, sbyte.MaxValue); break;
      case VolumeSampleType.UInt8: at[0] = (byte)Whole(0, byte.MaxValue); break;
      case VolumeSampleType.Int16: _Put(at, (ushort)(short)Whole(short.MinValue, short.MaxValue), isBigEndian); break;
      case VolumeSampleType.UInt16: _Put(at, (ushort)Whole(0, ushort.MaxValue), isBigEndian); break;
      case VolumeSampleType.Int32: _Put(at, (uint)(int)Whole(int.MinValue, int.MaxValue), isBigEndian); break;
      case VolumeSampleType.UInt32: _Put(at, (uint)Whole(0, uint.MaxValue), isBigEndian); break;
      case VolumeSampleType.Int64: _Put(at, (ulong)(long)Whole(long.MinValue, long.MaxValue), isBigEndian); break;
      case VolumeSampleType.UInt64: _Put(at, (ulong)Whole(0, ulong.MaxValue), isBigEndian); break;
      case VolumeSampleType.Float32 or VolumeSampleType.ComplexFloat32:
        at.Clear();
        _Put(at, BitConverter.SingleToUInt32Bits((float)value), isBigEndian);
        break;
      default:
        at.Clear();
        _Put(at, BitConverter.DoubleToUInt64Bits(value), isBigEndian);
        break;
    }
  }

  private static void _Put(Span<byte> at, ushort value, bool isBigEndian) {
    if (isBigEndian) BinaryPrimitives.WriteUInt16BigEndian(at, value);
    else BinaryPrimitives.WriteUInt16LittleEndian(at, value);
  }

  private static void _Put(Span<byte> at, uint value, bool isBigEndian) {
    if (isBigEndian) BinaryPrimitives.WriteUInt32BigEndian(at, value);
    else BinaryPrimitives.WriteUInt32LittleEndian(at, value);
  }

  private static void _Put(Span<byte> at, ulong value, bool isBigEndian) {
    if (isBigEndian) BinaryPrimitives.WriteUInt64BigEndian(at, value);
    else BinaryPrimitives.WriteUInt64LittleEndian(at, value);
  }

  /// <summary>Reverses the bytes of every number in place, which turns one byte order into the other.</summary>
  public static void Swap(Span<byte> data, VolumeSampleType type) {
    var size = IsComplex(type) ? BytesPer(type) / 2 : BytesPer(type);
    if (size < 2)
      return;

    for (var at = 0; at + size <= data.Length; at += size)
      data.Slice(at, size).Reverse();
  }

  /// <summary>How the numbers of a whole volume become grey samples.</summary>
  /// <param name="Depth">8 or 16: the bits of the grey samples.</param>
  /// <param name="IsDirect">Whether a sample is the number itself rather than its place between the lowest and the highest.</param>
  public readonly record struct Range(int Depth, bool IsDirect, double Lowest, double Highest) {

    /// <summary>The range of numbers.</summary>
    /// <param name="type">What the numbers are stored as.</param>
    /// <param name="values">Every number of the volume, after any scaling.</param>
    /// <param name="isScaled">Whether the numbers are not the stored ones; then even bytes are spread.</param>
    public static Range Of(VolumeSampleType type, IEnumerable<double> values, bool isScaled = false) {
      if (!isScaled && type == VolumeSampleType.UInt8)
        return new(8, true, 0, byte.MaxValue);
      // Ones would be all but black among sixteen bits; a mask is shown black and white.
      if (!isScaled && type == VolumeSampleType.Bit)
        return new(16, false, 0, 1);
      if (!isScaled && type == VolumeSampleType.UInt16)
        return new(16, true, 0, ushort.MaxValue);

      var lowest = double.PositiveInfinity;
      var highest = double.NegativeInfinity;
      var isWhole = true;
      foreach (var value in values) {
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
        isWhole &= value == Math.Floor(value);
      }

      if (lowest > highest)
        lowest = highest = 0;

      return isWhole && IsInteger(type) && lowest >= 0 && highest <= ushort.MaxValue
        ? new(16, true, lowest, highest)
        : new(16, false, lowest, highest);
    }

    /// <summary>The grey sample for a number. What is no number has none and is black.</summary>
    public ushort Sample(double value)
      => this.IsDirect ? (ushort)Math.Clamp(value, 0, this.Depth == 8 ? byte.MaxValue : ushort.MaxValue)
        : double.IsNaN(value) || this.Highest <= this.Lowest ? (ushort)0
        : (ushort)Math.Round(Math.Clamp((value - this.Lowest) / (this.Highest - this.Lowest), 0, 1) * ushort.MaxValue);
  }

  /// <summary>Draws a slice.</summary>
  /// <param name="width">Numbers in a row.</param>
  /// <param name="height">Rows.</param>
  /// <param name="value">The number at a pixel, counted row after row from the top left.</param>
  /// <param name="range">How the numbers become grey samples; see <see cref="Range.Of"/>.</param>
  /// <param name="prefix">What the text entries of type and range start with, such as <c>GIPL.</c>.</param>
  /// <param name="typeName">The name of the stored type, for the picture to carry along.</param>
  public static RawImage Render(int width, int height, Func<int, double> value, Range range, string prefix, string typeName) {
    var count = checked(width * height);
    var entries = new List<TextMetadataEntry> { new(prefix + "DataType", typeName) };
    if (!range.IsDirect) {
      entries.Add(new(prefix + "Lowest", range.Lowest.ToString("R", CultureInfo.InvariantCulture)));
      entries.Add(new(prefix + "Highest", range.Highest.ToString("R", CultureInfo.InvariantCulture)));
    }

    byte[] pixels;
    if (range.Depth == 8) {
      pixels = new byte[count];
      for (var i = 0; i < count; ++i)
        pixels[i] = (byte)range.Sample(value(i));
    } else {
      pixels = new byte[checked(count * 2)];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), range.Sample(value(i)));
    }

    return new() {
      Width = width,
      Height = height,
      Format = range.Depth == 8 ? PixelFormat.Gray8 : PixelFormat.Gray16,
      PixelData = pixels,
      Metadata = new() { TextEntries = entries },
    };
  }

  /// <summary>The numbers a picture stands for, and the type they want to be stored as.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="prefix">What the text entries of type and range start with.</param>
  /// <param name="parse">Turns a stored type's name back into the type, or <c>null</c> where it is unknown.</param>
  /// <returns>
  /// The type the picture names, or what fits its samples: bytes for eight bits, unsigned words for more, single
  /// precision for floating-point samples. The numbers are row after row; colour becomes grey.
  /// </returns>
  public static (VolumeSampleType Type, double[] Values) Gather(RawImage image, string prefix, Func<string, VolumeSampleType?> parse) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A volume needs a picture of at least one pixel.", nameof(image));

    var count = checked(image.Width * image.Height);
    var values = new double[count];
    if (image.IsFloatingPoint) {
      var floats = image.EnsureFormat(PixelFormat.GrayF32).PixelData;
      for (var i = 0; i < count; ++i)
        values[i] = BinaryPrimitives.ReadSingleLittleEndian(floats.AsSpan(i * 4));

      return (VolumeSampleType.Float32, values);
    }

    VolumeSampleType? type = null;
    double? lowest = null, highest = null;
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.Equals(prefix + "DataType", StringComparison.OrdinalIgnoreCase))
        type = parse(entry.Text);
      else if (entry.Keyword.Equals(prefix + "Lowest", StringComparison.OrdinalIgnoreCase))
        lowest = _Number(entry.Text);
      else if (entry.Keyword.Equals(prefix + "Highest", StringComparison.OrdinalIgnoreCase))
        highest = _Number(entry.Text);

    var isDeep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    if (type != null && lowest <= highest) {
      var words = image.EnsureFormat(PixelFormat.Gray16).PixelData;
      for (var i = 0; i < count; ++i)
        values[i] = lowest.Value + BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)) / (double)ushort.MaxValue * (highest.Value - lowest.Value);

      if (IsInteger(type.Value))
        for (var i = 0; i < count; ++i)
          values[i] = Math.Round(values[i]);

      return (type.Value, values);
    }

    if (!isDeep) {
      var bytes = image.EnsureFormat(PixelFormat.Gray8).PixelData;
      for (var i = 0; i < count; ++i)
        values[i] = bytes[i];

      return (type is { } named && named != VolumeSampleType.UInt8 && _Holds(named, 0, byte.MaxValue) ? named : VolumeSampleType.UInt8, values);
    }

    var gray = image.EnsureFormat(PixelFormat.Gray16).PixelData;
    var highestWord = 0;
    for (var i = 0; i < count; ++i) {
      var word = BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(i * 2));
      values[i] = word;
      highestWord = Math.Max(highestWord, word);
    }

    return (type is { } kept && _Holds(kept, 0, highestWord) ? kept : VolumeSampleType.UInt16, values);
  }

  /// <summary>Whether a type holds every whole number between two.</summary>
  private static bool _Holds(VolumeSampleType type, double lowest, double highest) => type switch {
    VolumeSampleType.Bit => lowest >= 0 && highest <= 1,
    VolumeSampleType.Int8 => lowest >= sbyte.MinValue && highest <= sbyte.MaxValue,
    VolumeSampleType.UInt8 => lowest >= 0 && highest <= byte.MaxValue,
    VolumeSampleType.Int16 => lowest >= short.MinValue && highest <= short.MaxValue,
    VolumeSampleType.UInt16 => lowest >= 0 && highest <= ushort.MaxValue,
    _ => true,
  };

  private static double? _Number(string text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

  /// <summary>Turns a stored type's name back into the type.</summary>
  public static VolumeSampleType? Parse(string text) => Enum.TryParse<VolumeSampleType>(text, true, out var type) ? type : null;
}
