using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Gnf;

/// <summary>
/// Unpacks the plain (not block-compressed) GCN image data formats into components X, Y, Z, W.
/// </summary>
/// <remarks>
/// A format's name lists its fields from the most significant end, so X sits in the lowest bits
/// (5_6_5 is X5 Y6 Z5 from bit 0 up, 10_11_11 is X11 Y11 Z10, 2_10_10_10 is X10 Y10 Z10 W2). Fields of
/// 32 bits or more are whole little-endian words. Number formats follow the GCN ISA: UNORM and SRGB
/// scale to 0–1 (SRGB values are left encoded), SNORM to −1–1, UINT/USCALED and SINT/SSCALED keep the
/// integer value, FLOAT reads IEEE halves and singles and the unsigned 11- and 10-bit floats.
/// </remarks>
internal static class GnfPixels {

  internal const int NumberUnorm = 0;
  internal const int NumberSnorm = 1;
  internal const int NumberUscaled = 2;
  internal const int NumberSscaled = 3;
  internal const int NumberUint = 4;
  internal const int NumberSint = 5;
  internal const int NumberSnormNz = 6;
  internal const int NumberFloat = 7;
  internal const int NumberSrgb = 9;

  internal const int Format5_9_9_9 = 34;

  /// <summary>Field widths from bit 0 up (X first); empty for formats not handled here.</summary>
  internal static int[] Fields(int format) => format switch {
    1 => [8],
    2 => [16],
    3 => [8, 8],
    4 => [32],
    5 => [16, 16],
    6 => [11, 11, 10],
    7 => [10, 11, 11],
    8 => [2, 10, 10, 10],
    9 => [10, 10, 10, 2],
    10 => [8, 8, 8, 8],
    11 => [32, 32],
    12 => [16, 16, 16, 16],
    13 => [32, 32, 32],
    14 => [32, 32, 32, 32],
    16 => [5, 6, 5],
    17 => [5, 5, 5, 1],
    18 => [1, 5, 5, 5],
    19 => [4, 4, 4, 4],
    Format5_9_9_9 => [9, 9, 9, 5],
    57 => [4, 4],
    58 => [5, 5, 6],
    _ => [],
  };

  /// <summary>Total bits of one texel.</summary>
  internal static int Bits(int format, int[] fields) {
    var bits = 0;
    foreach (var field in fields)
      bits += field;
    return bits;
  }

  /// <summary>The pixel format a plain format and number format decode to.</summary>
  /// <exception cref="NotSupportedException">The pair has no meaning (float for integer-only widths and the like).</exception>
  internal static PixelFormat Target(int format, int number) {
    var fields = Fields(format);
    var widest = 0;
    foreach (var field in fields)
      widest = Math.Max(widest, field);

    switch (number) {
      case NumberUnorm or NumberSrgb when format == Format5_9_9_9 || format is 6 or 7:
        throw new NotSupportedException($"GNF data format {format} is a float format; number format {number} is not decoded for it.");
      case NumberUnorm or NumberSrgb:
        return widest <= 8 ? PixelFormat.Rgba32 : widest <= 16 ? PixelFormat.Rgba64 : PixelFormat.RgbaF32;
      case NumberFloat when format == Format5_9_9_9 || format is 6 or 7 || widest is 16 or 32 && _Uniform(fields):
        return PixelFormat.RgbaF32;
      case NumberFloat:
        throw new NotSupportedException($"GNF data format {format} has no float interpretation.");
      case NumberSnorm or NumberSnormNz or NumberUscaled or NumberSscaled or NumberUint or NumberSint when format != Format5_9_9_9 && format is not (6 or 7):
        return PixelFormat.RgbaF32;
      default:
        throw new NotSupportedException($"GNF number format {number} is not decoded for data format {format}.");
    }
  }

  private static bool _Uniform(int[] fields) {
    foreach (var field in fields)
      if (field != fields[0])
        return false;
    return true;
  }

  /// <summary>Unpacks a UNORM/SRGB texel of at most eight bits per field to bytes X, Y, Z, W (missing ones zero, W one).</summary>
  internal static void Unorm8(int format, ReadOnlySpan<byte> source, Span<byte> xyzw) {
    var fields = Fields(format);
    xyzw[..4].Clear();
    xyzw[3] = 255;
    var raw = _Raw(source, Bits(format, fields));
    var shift = 0;
    for (var i = 0; i < fields.Length; ++i) {
      var width = fields[i];
      var value = (int)(raw >> shift & ((1UL << width) - 1));
      xyzw[i] = _Expand(value, width);
      shift += width;
    }
  }

  /// <summary>Unpacks any handled texel to float components X, Y, Z, W (missing ones zero, W one).</summary>
  internal static void Decode(int format, int number, ReadOnlySpan<byte> source, Span<float> xyzw) {
    xyzw[..4].Clear();
    xyzw[3] = 1f;
    var fields = Fields(format);
    if (format == Format5_9_9_9) {
      var packed = BinaryPrimitives.ReadUInt32LittleEndian(source);
      var scale = MathF.Pow(2f, (int)(packed >> 27) - 15 - 9);
      for (var i = 0; i < 3; ++i)
        xyzw[i] = (packed >> (9 * i) & 0x1FF) * scale;
      return;
    }

    var bits = Bits(format, fields);
    if (bits > 64) {
      for (var i = 0; i < fields.Length; ++i)
        xyzw[i] = _Value(BinaryPrimitives.ReadUInt32LittleEndian(source[(4 * i)..]), 32, number);
      return;
    }

    var raw = _Raw(source, bits);
    var shift = 0;
    for (var i = 0; i < fields.Length; ++i) {
      var width = fields[i];
      xyzw[i] = _Value((uint)(raw >> shift & (width == 64 ? ulong.MaxValue : (1UL << width) - 1)), width, number);
      shift += width;
    }
  }

  private static ulong _Raw(ReadOnlySpan<byte> source, int bits) {
    ulong raw = 0;
    for (var i = 0; i < (bits + 7) / 8; ++i)
      raw |= (ulong)source[i] << (8 * i);
    return raw;
  }

  private static float _Value(uint value, int width, int number) {
    var max = width == 32 ? uint.MaxValue : (1u << width) - 1;
    switch (number) {
      case NumberUnorm or NumberSrgb:
        return (float)((double)value / max);
      case NumberSnorm or NumberSnormNz: {
        var signed = _Signed(value, width);
        var limit = (double)((1L << (width - 1)) - 1);
        return (float)Math.Max(-1.0, signed / limit);
      }
      case NumberUint or NumberUscaled:
        return value;
      case NumberSint or NumberSscaled:
        return _Signed(value, width);
      default:
        return width switch {
          32 => BitConverter.UInt32BitsToSingle(value),
          16 => (float)BitConverter.UInt16BitsToHalf((ushort)value),
          11 => _SmallFloat(value, 6),
          _ => _SmallFloat(value, 5),
        };
    }
  }

  private static long _Signed(uint value, int width) => width == 32 ? (int)value : value >= 1u << (width - 1) ? value - (1L << width) : value;

  /// <summary>An unsigned float with a five-bit exponent (bias 15) and <paramref name="mantissaBits"/> mantissa bits.</summary>
  private static float _SmallFloat(uint value, int mantissaBits) {
    var exponent = (int)(value >> mantissaBits) & 0x1F;
    var mantissa = (float)(value & ((1u << mantissaBits) - 1)) / (1 << mantissaBits);
    return exponent switch {
      0 => mantissa * MathF.Pow(2f, -14),
      31 => mantissa == 0 ? float.PositiveInfinity : float.NaN,
      _ => (1f + mantissa) * MathF.Pow(2f, exponent - 15),
    };
  }

  /// <summary>Widens a <paramref name="bits"/>-bit field to eight bits by bit replication.</summary>
  private static byte _Expand(int value, int bits) => bits switch {
    8 => (byte)value,
    1 => (byte)(value * 255),
    _ => (byte)(value << (8 - bits) | value >> (2 * bits - 8 < 0 ? 0 : 2 * bits - 8)),
  };
}
