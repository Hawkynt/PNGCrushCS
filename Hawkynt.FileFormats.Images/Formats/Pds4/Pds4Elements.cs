using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.Pds4;

/// <summary>Elements of every type as numbers. Those handed in and out here have their low byte first.</summary>
internal static class Pds4Elements {

  /// <summary>ISIS's marker for no data, which labels use for fractions too: the fifth lowest number of 32 bits.</summary>
  public static readonly double SingleNull = BitConverter.UInt32BitsToSingle(0xFF7FFFFB);

  /// <summary>The same for fractions of 64 bits.</summary>
  public static readonly double DoubleNull = BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFB);

  public static bool IsComplex(Pds4DataType type) => type >= Pds4DataType.ComplexLSB8;

  public static bool IsWhole(Pds4DataType type) => type < Pds4DataType.IEEE754LSBSingle;

  public static bool IsHighByteFirst(Pds4DataType type) => type > Pds4DataType.SignedByte && ((int)type & 1) != 0;

  private static bool _IsSigned(Pds4DataType type) => type is Pds4DataType.SignedByte or Pds4DataType.SignedLSB2 or Pds4DataType.SignedMSB2 or Pds4DataType.SignedLSB4 or Pds4DataType.SignedMSB4 or Pds4DataType.SignedLSB8 or Pds4DataType.SignedMSB8;

  /// <summary>How many bytes a number takes; a complex one is two of them.</summary>
  public static int PartSizeOf(Pds4DataType type) => type switch {
    Pds4DataType.UnsignedByte or Pds4DataType.SignedByte => 1,
    <= Pds4DataType.SignedMSB2 => 2,
    <= Pds4DataType.SignedMSB4 => 4,
    <= Pds4DataType.SignedMSB8 => 8,
    Pds4DataType.IEEE754LSBSingle or Pds4DataType.IEEE754MSBSingle or Pds4DataType.ComplexLSB8 or Pds4DataType.ComplexMSB8 => 4,
    _ => 8,
  };

  public static int SizeOf(Pds4DataType type) => IsComplex(type) ? 2 * PartSizeOf(type) : PartSizeOf(type);

  /// <summary>The lowest and highest number a type of whole ones can hold.</summary>
  public static (Int128 Lowest, Int128 Highest) RangeOf(Pds4DataType type) {
    var bits = PartSizeOf(type) * 8;
    return _IsSigned(type) ? (-(Int128.One << bits - 1), (Int128.One << bits - 1) - 1) : (0, (Int128.One << bits) - 1);
  }

  public static Int128 LoadWhole(ReadOnlySpan<byte> at, Pds4DataType type) => (PartSizeOf(type), _IsSigned(type)) switch {
    (1, false) => at[0],
    (1, true) => (sbyte)at[0],
    (2, false) => BinaryPrimitives.ReadUInt16LittleEndian(at),
    (2, true) => BinaryPrimitives.ReadInt16LittleEndian(at),
    (4, false) => BinaryPrimitives.ReadUInt32LittleEndian(at),
    (4, true) => BinaryPrimitives.ReadInt32LittleEndian(at),
    (_, false) => BinaryPrimitives.ReadUInt64LittleEndian(at),
    _ => BinaryPrimitives.ReadInt64LittleEndian(at),
  };

  /// <summary>Reads a number, or the first part of a complex one.</summary>
  public static double Load(ReadOnlySpan<byte> at, Pds4DataType type)
    => IsWhole(type) ? (double)LoadWhole(at, type)
      : PartSizeOf(type) == 4 ? BinaryPrimitives.ReadSingleLittleEndian(at)
      : BinaryPrimitives.ReadDoubleLittleEndian(at);

  public static void Store(Span<byte> at, Pds4DataType type, double value) {
    var size = PartSizeOf(type);
    if (!IsWhole(type)) {
      if (size == 4)
        BinaryPrimitives.WriteSingleLittleEndian(at, (float)value);
      else
        BinaryPrimitives.WriteDoubleLittleEndian(at, value);
      return;
    }

    var bits = value < 0 ? (ulong)(long)value : (ulong)value;
    for (var i = 0; i < size; ++i, bits >>= 8)
      at[i] = (byte)bits;
  }

  /// <summary>Whether a type can store a number. Fractions are rounded to those it has.</summary>
  public static bool Fits(Pds4DataType type, double value) {
    if (!IsWhole(type))
      return PartSizeOf(type) == 8 || !double.IsFinite(value) || Math.Abs(value) <= float.MaxValue;
    if (!double.IsInteger(value))
      return false;

    // 2^64 is the first number too large for 64 bits, and the highest one of them would be rounded to it.
    var (lowest, highest) = RangeOf(type);
    return value >= (double)lowest && value < (double)(highest + 1);
  }

  /// <summary>Finds a number for elements without data that no other element has.</summary>
  /// <returns>The number, or <c>null</c> where every number of the type is in use.</returns>
  public static double? UnusedOf(Pds4DataType type, IEnumerable<double[]> bands) {
    var used = new HashSet<double>();
    foreach (var band in bands)
      used.UnionWith(band);

    if (!IsWhole(type)) {
      var usual = PartSizeOf(type) == 4 ? SingleNull : DoubleNull;
      return used.Contains(usual) ? double.NaN : usual;
    }

    var (lowest, highest) = RangeOf(type);
    if (PartSizeOf(type) < 8 && !used.Contains((double)highest) && lowest == 0)
      return (double)highest;

    // Numbers of 64 bits come out as doubles, of which the lowest are far apart; those in use are fewer than are tried.
    var step = PartSizeOf(type) == 8 ? (Int128)2048 : 1;
    for (var value = lowest; value <= highest; value += step)
      if (!used.Contains((double)value))
        return (double)value;

    return null;
  }

  /// <summary>Writes a number as a label has it: whole ones in digits, fractions as their bits, so that none is lost.</summary>
  public static string TextOf(double value, Pds4DataType type)
    => IsWhole(type) ? ((Int128)value).ToString(CultureInfo.InvariantCulture)
      : PartSizeOf(type) == 4 ? $"0x{BitConverter.SingleToUInt32Bits((float)value):X8}"
      : $"0x{BitConverter.DoubleToUInt64Bits(value):X16}";

  /// <summary>Reads a constant of a label for elements of whole numbers. One the type cannot hold is never met.</summary>
  public static Int128? WholeOf(string text, Pds4DataType type) {
    if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
      if (!ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
        return null;

      // As many digits as the type has are its bits, sign and all.
      var size = PartSizeOf(type);
      return _IsSigned(type) && text.Length == 2 + 2 * size && bits >> size * 8 - 1 != 0 ? (Int128)bits - (Int128.One << size * 8) : bits;
    }

    return Int128.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? whole
      : NumberOf(text) is { } number && double.IsInteger(number) && Math.Abs(number) < 1e30 ? (Int128)number
      : null;
  }

  /// <summary>Reads a constant of a label for elements that are fractions.</summary>
  public static double? FractionOf(string text, Pds4DataType type) {
    double? value = null;
    if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
      value = NumberOf(text);
    else if (ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
      value = text.Length switch {
        10 => BitConverter.UInt32BitsToSingle((uint)bits),
        18 => BitConverter.UInt64BitsToDouble(bits),
        _ => null,
      };

    return PartSizeOf(type) == 4 ? (float?)value : value;
  }

  /// <summary>Reads a number of a label, which may be infinite or none at all.</summary>
  public static double? NumberOf(string? text) => text?.Trim().ToUpperInvariant() switch {
    null or "" => null,
    "NAN" => double.NaN,
    "INF" or "+INF" or "INFINITY" or "+INFINITY" => double.PositiveInfinity,
    "-INF" or "-INFINITY" => double.NegativeInfinity,
    var number => double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null,
  };
}
