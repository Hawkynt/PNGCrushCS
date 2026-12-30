using System;
using System.Buffers.Binary;

namespace FileFormat.NetCdf;

/// <summary>What there is to know about the types: their sizes, their fill values, and how their numbers are read and written.</summary>
internal static class NetCdfNumbers {

  public static bool IsKnown(int type) => type is >= (int)NetCdfType.Byte and <= (int)NetCdfType.UInt64;

  public static int SizeOf(NetCdfType type) => type switch {
    NetCdfType.Byte or NetCdfType.Char or NetCdfType.UByte => 1,
    NetCdfType.Short or NetCdfType.UShort => 2,
    NetCdfType.Int or NetCdfType.UInt or NetCdfType.Float => 4,
    _ => 8,
  };

  public static bool IsFloatingPoint(NetCdfType type) => type is NetCdfType.Float or NetCdfType.Double;

  /// <summary>Whether the type is one that CDF-5 added.</summary>
  public static bool NeedsVersion5(NetCdfType type) => type >= NetCdfType.UByte;

  /// <summary>What a value nobody wrote is, by <c>netcdf.h</c>'s <c>NC_FILL_*</c>.</summary>
  public static double FillValue(NetCdfType type) => type switch {
    NetCdfType.Byte => -127,
    NetCdfType.Char => 0,
    NetCdfType.Short => -32767,
    NetCdfType.Int => -2147483647,
    NetCdfType.Float or NetCdfType.Double => 9.9692099683868690e+36,
    NetCdfType.UByte => 255,
    NetCdfType.UShort => 65535,
    NetCdfType.UInt => 4294967295,
    NetCdfType.Int64 => -9223372036854775806,
    _ => 18446744073709551614,
  };

  /// <summary>The smallest and the largest number of a type.</summary>
  public static (double Lowest, double Highest) RangeOf(NetCdfType type, bool isUnsigned) {
    if (IsFloatingPoint(type))
      return type == NetCdfType.Float ? (float.MinValue, float.MaxValue) : (double.MinValue, double.MaxValue);

    var span = Math.Pow(2, SizeOf(type) * 8);
    return isUnsigned ? (0, span - 1) : (-span / 2, span / 2 - 1);
  }

  /// <summary>Reads a number, taking types that have a sign for ones without where <paramref name="isUnsigned"/> says so.</summary>
  public static double Read(ReadOnlySpan<byte> data, NetCdfType type, bool isUnsigned) => type switch {
    NetCdfType.Byte => isUnsigned ? data[0] : (sbyte)data[0],
    NetCdfType.Char or NetCdfType.UByte => data[0],
    NetCdfType.Short => isUnsigned ? BinaryPrimitives.ReadUInt16BigEndian(data) : BinaryPrimitives.ReadInt16BigEndian(data),
    NetCdfType.UShort => BinaryPrimitives.ReadUInt16BigEndian(data),
    NetCdfType.Int => isUnsigned ? BinaryPrimitives.ReadUInt32BigEndian(data) : BinaryPrimitives.ReadInt32BigEndian(data),
    NetCdfType.UInt => BinaryPrimitives.ReadUInt32BigEndian(data),
    NetCdfType.Float => BinaryPrimitives.ReadSingleBigEndian(data),
    NetCdfType.Double => BinaryPrimitives.ReadDoubleBigEndian(data),
    NetCdfType.Int64 => isUnsigned ? BinaryPrimitives.ReadUInt64BigEndian(data) : BinaryPrimitives.ReadInt64BigEndian(data),
    _ => BinaryPrimitives.ReadUInt64BigEndian(data),
  };

  /// <summary>Writes a number that fits the type, with or without a sign.</summary>
  public static void Write(Span<byte> data, NetCdfType type, double value) {
    switch (type) {
      case NetCdfType.Float:
        BinaryPrimitives.WriteSingleBigEndian(data, (float)value);
        return;
      case NetCdfType.Double:
        BinaryPrimitives.WriteDoubleBigEndian(data, value);
        return;
    }

    var bits = value < 0 ? (ulong)(long)value : (ulong)value;
    switch (SizeOf(type)) {
      case 1:
        data[0] = (byte)bits;
        break;
      case 2:
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)bits);
        break;
      case 4:
        BinaryPrimitives.WriteUInt32BigEndian(data, (uint)bits);
        break;
      default:
        BinaryPrimitives.WriteUInt64BigEndian(data, bits);
        break;
    }
  }

  public static byte[] ToBytes(NetCdfType type, ReadOnlySpan<double> values) {
    var size = SizeOf(type);
    var result = new byte[checked(values.Length * size)];
    for (var i = 0; i < values.Length; ++i)
      Write(result.AsSpan(i * size), type, values[i]);

    return result;
  }
}
