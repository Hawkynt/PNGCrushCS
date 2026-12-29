using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Grib;

/// <summary>How GRIB writes numbers: high byte first, negative ones with a sign bit and their magnitude.</summary>
internal static class GribNumbers {

  /// <summary>Reads a number without a sign of up to four bytes.</summary>
  public static uint Unsigned(ReadOnlySpan<byte> data, int offset, int size) {
    if (offset < 0 || offset + size > data.Length)
      throw new InvalidDataException($"A GRIB section of {data.Length} bytes ends before its byte {offset + size}.");

    var result = 0u;
    foreach (var part in data.Slice(offset, size))
      result = result << 8 | part;

    return result;
  }

  /// <summary>Reads a number whose highest bit is its sign and the rest its magnitude.</summary>
  public static int Signed(ReadOnlySpan<byte> data, int offset, int size) {
    var bits = Unsigned(data, offset, size);
    var sign = 1u << size * 8 - 1;
    return (bits & sign) != 0 ? -(int)(bits & sign - 1) : (int)bits;
  }

  public static int Int(ReadOnlySpan<byte> data, int offset) => Signed(data, offset, 4);

  public static float Float(ReadOnlySpan<byte> data, int offset) => BitConverter.UInt32BitsToSingle(Unsigned(data, offset, 4));

  /// <summary>Reads a float of IBM's System/360: a sign, a power of 16 and 24 bits.</summary>
  public static double IbmFloat(ReadOnlySpan<byte> data, int offset) {
    var bits = Unsigned(data, offset, 4);
    var value = Math.ScaleB(bits & 0xFFFFFF, 4 * ((int)(bits >> 24 & 0x7F) - 70));
    return (bits & 0x80000000) != 0 ? -value : value;
  }

  /// <summary>The largest IBM float that is not above a value.</summary>
  public static uint ToIbmFloat(double value) {
    if (value == 0)
      return 0;

    var magnitude = Math.Abs(value);
    var exponent = 0;
    while (Math.ScaleB(magnitude, -4 * exponent) >= 1)
      ++exponent;
    while (exponent > -64 && Math.ScaleB(magnitude, -4 * exponent) < 1d / 16)
      --exponent;

    var scaled = Math.ScaleB(magnitude, 24 - 4 * exponent);
    var mantissa = (uint)(value < 0 ? Math.Ceiling(scaled) : Math.Floor(scaled));
    if (mantissa >> 24 != 0) {
      mantissa >>= 4;
      ++exponent;
    }

    if (exponent > 63)
      throw new ArgumentOutOfRangeException(nameof(value), value, "The number is too large for GRIB 1.");

    return (value < 0 ? 0x80000000u : 0) | (uint)(exponent + 64) << 24 | mantissa;
  }

  public static void PutUnsigned(Span<byte> data, int offset, int size, uint value) {
    for (var i = size - 1; i >= 0; --i, value >>= 8)
      data[offset + i] = (byte)value;
  }

  public static void PutSigned(Span<byte> data, int offset, int size, int value)
    => PutUnsigned(data, offset, size, value < 0 ? 1u << size * 8 - 1 | (uint)-value : (uint)value);

  public static void PutFloat(Span<byte> data, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(data[offset..], value);

  /// <summary>What packed numbers are multiplied by. Both scales are 16 bits, so the result is finite only where the file means it.</summary>
  public static double PowerOfTwo(int exponent) => Math.Pow(2, exponent);

  public static double PowerOfTen(int exponent) => Math.Pow(10, exponent);
}
