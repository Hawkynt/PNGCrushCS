using System;
using System.IO;

namespace FileFormat.Nut;

/// <summary>The NUT primitives: <c>v</c>/<c>s</c> variable-length numbers, the startcodes and the CRC.</summary>
internal static class NutCodec {

  internal const ulong MAIN_STARTCODE = 0x7A561F5F04ADUL + ((((ulong)'N' << 8) + 'M') << 48);
  internal const ulong STREAM_STARTCODE = 0x11405BF2F9DBUL + ((((ulong)'N' << 8) + 'S') << 48);
  internal const ulong SYNCPOINT_STARTCODE = 0xE4ADEECA4569UL + ((((ulong)'N' << 8) + 'K') << 48);
  internal const ulong INDEX_STARTCODE = 0xDD672F23E64EUL + ((((ulong)'N' << 8) + 'X') << 48);
  internal const ulong INFO_STARTCODE = 0xAB68B596BA78UL + ((((ulong)'N' << 8) + 'I') << 48);

  /// <summary><c>"nut/multimedia container\0"</c>, the first 25 bytes of every NUT file.</summary>
  internal static ReadOnlySpan<byte> FileId => "nut/multimedia container\0"u8;

  internal const int FLAG_KEY = 1;
  internal const int FLAG_EOR = 2;
  internal const int FLAG_CODED_PTS = 8;
  internal const int FLAG_STREAM_ID = 16;
  internal const int FLAG_SIZE_MSB = 32;
  internal const int FLAG_CHECKSUM = 64;
  internal const int FLAG_RESERVED = 128;
  internal const int FLAG_SM_DATA = 256;
  internal const int FLAG_HEADER_IDX = 1024;
  internal const int FLAG_MATCH_TIME = 2048;
  internal const int FLAG_CODED = 4096;
  internal const int FLAG_INVALID = 8192;

  internal const int BROADCAST_MODE = 1;

  private static readonly uint[] _table = _BuildTable();

  private static uint[] _BuildTable() {
    var table = new uint[256];
    for (var i = 0; i < 256; ++i) {
      var register = (uint)i << 24;
      for (var bit = 0; bit < 8; ++bit)
        register = (register & 0x80000000) != 0 ? (register << 1) ^ 0x04C11DB7u : register << 1;
      table[i] = register;
    }

    return table;
  }

  /// <summary>The NUT checksum: CRC-32 with generator 0x104C11DB7, unreflected, starting at zero, not inverted.</summary>
  internal static uint Crc(ReadOnlySpan<byte> data, uint register = 0) {
    foreach (var value in data)
      register = (register << 8) ^ _table[(byte)((register >> 24) ^ value)];
    return register;
  }

  /// <summary>Reads a <c>v</c>: seven bits a byte, most significant first, high bit set on all but the last.</summary>
  internal static ulong ReadV(ReadOnlySpan<byte> data, ref int at) {
    ulong value = 0;
    for (var count = 0; ; ++count) {
      if (at >= data.Length)
        throw new InvalidDataException("A NUT variable-length number runs past the end of its packet.");
      if (count == 9)
        throw new InvalidDataException("A NUT variable-length number is longer than 63 bits.");

      var b = data[at++];
      value = value << 7 | (uint)(b & 0x7F);
      if ((b & 0x80) == 0)
        return value;
    }
  }

  /// <summary>Reads a <c>v</c> that must fit an <see cref="int"/> no larger than <paramref name="limit"/>.</summary>
  internal static int ReadSmall(ReadOnlySpan<byte> data, ref int at, long limit, string what) {
    var value = ReadV(data, ref at);
    if (value > (ulong)limit)
      throw new InvalidDataException($"NUT {what} is {value}, above the limit of {limit}.");
    return (int)value;
  }

  /// <summary>Reads an <c>s</c>: a <c>v</c> folded so that 0, -1, 1, -2, 2, … map to 0, 1, 2, 3, 4, ….</summary>
  internal static long ReadS(ReadOnlySpan<byte> data, ref int at) {
    var temp = ReadV(data, ref at) + 1;
    return (temp & 1) != 0 ? -(long)(temp >> 1) : (long)(temp >> 1);
  }

  /// <summary>Reads a <c>vb</c>: a <c>v</c> length and that many bytes, checked against what remains.</summary>
  internal static ReadOnlySpan<byte> ReadVb(ReadOnlySpan<byte> data, ref int at) {
    var length = ReadV(data, ref at);
    if (length > (ulong)(data.Length - at))
      throw new InvalidDataException($"A NUT byte string declares {length} bytes but only {data.Length - at} remain in its packet.");

    var result = data.Slice(at, (int)length);
    at += (int)length;
    return result;
  }

  internal static void WriteV(Stream output, ulong value) {
    Span<byte> bytes = stackalloc byte[10];
    var count = 0;
    do {
      bytes[count++] = (byte)(value & 0x7F);
      value >>= 7;
    } while (value != 0);

    for (var i = count - 1; i >= 0; --i)
      output.WriteByte((byte)(bytes[i] | (i != 0 ? 0x80 : 0)));
  }

  internal static int LengthOfV(ulong value) {
    var count = 1;
    while ((value >>= 7) != 0)
      ++count;
    return count;
  }

  internal static void WriteS(Stream output, long value)
    => WriteV(output, value > 0 ? (ulong)value * 2 - 1 : (ulong)(-value) * 2);

  internal static void WriteVb(Stream output, ReadOnlySpan<byte> value) {
    WriteV(output, (ulong)value.Length);
    output.Write(value);
  }

  /// <summary>
  /// <c>convert_ts</c> of the NUT specification: a timestamp from one time base to another, rounded down,
  /// computed without the overflow the obvious product would risk.
  /// </summary>
  internal static long Convert(long value, long fromNumerator, long fromDenominator, long toNumerator, long toDenominator) {
    var product = (Int128)value * fromNumerator * toDenominator;
    var divisor = (Int128)fromDenominator * toNumerator;
    var quotient = product / divisor;
    if (product % divisor != 0 && (product < 0) != (divisor < 0))
      --quotient;
    return (long)quotient;
  }
}
