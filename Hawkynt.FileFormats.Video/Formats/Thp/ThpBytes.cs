using System;
using System.Buffers.Binary;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Thp;

/// <summary>The numbers of THP files, which the consoles store with the high byte first and the Switch with the low one.</summary>
internal static class ThpBytes {

  internal static uint Read32(ReadOnlySpan<byte> data, int at, bool littleEndian)
    => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : BinaryPrimitives.ReadUInt32BigEndian(data[at..]);

  internal static short Read16(ReadOnlySpan<byte> data, int at, bool littleEndian)
    => littleEndian ? BinaryPrimitives.ReadInt16LittleEndian(data[at..]) : BinaryPrimitives.ReadInt16BigEndian(data[at..]);

  internal static void Write32(Span<byte> data, int at, uint value, bool littleEndian) {
    if (littleEndian)
      BinaryPrimitives.WriteUInt32LittleEndian(data[at..], value);
    else
      BinaryPrimitives.WriteUInt32BigEndian(data[at..], value);
  }

  /// <summary>The next multiple of 32, the size of the console's cache lines, which frames are padded to.</summary>
  internal static int Align32(int size) => checked(size + 31) & ~31;

  /// <summary>The exact value of a frame rate stored as a float, or <see cref="Rational.Unknown"/> if it is none.</summary>
  internal static Rational RateOf(float rate) {
    if (!float.IsFinite(rate) || rate is < 0.001f or > 100_000f)
      return Rational.Unknown;
    var bits = BitConverter.SingleToUInt32Bits(rate);
    long mantissa = (bits & 0x7FFFFF) | 0x800000;
    var exponent = (int)(bits >> 23) - 150;
    var shift = Math.Min(BitOperations.TrailingZeroCount(mantissa), Math.Max(0, -exponent));
    mantissa >>= shift;
    exponent += shift;
    return exponent >= 0 ? new(mantissa << exponent, 1) : new(mantissa, 1L << -exponent);
  }

  /// <summary>A stream's pictures a second: as stated, or one picture a tick of its clock.</summary>
  internal static Rational RateOf(MediaStreamInfo stream) {
    var rate = stream.FrameRate.IsKnown ? stream.FrameRate
      : stream.TimeBase.IsKnown ? new(stream.TimeBase.Denominator, stream.TimeBase.Numerator)
      : throw new NotSupportedException("The film needs a frame rate.");
    return rate is { Numerator: > 0, Denominator: > 0 } ? rate : throw new NotSupportedException($"{rate} is no frame rate.");
  }
}
