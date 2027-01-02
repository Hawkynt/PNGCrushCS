using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;

namespace FileFormat.Codecs.Lzma;

/// <summary>The .xz container around LZMA2: what liblzma's stream coder reads and writes, and what TIFF's LZMA compression (34925) stores per strip.</summary>
/// <remarks>
/// Layout from The .xz File Format, version 1.2.1 (Collin, Pavlov): a twelve-byte stream header
/// (<c>FD 37 7A 58 5A 00</c>, two flag bytes naming the check, their CRC-32), blocks — each a header
/// listing up to four filters, the coded data padded to four bytes, the check — then an index and a
/// footer. Only the filters TIFF writers use are read: LZMA2 (0x21), optionally behind the delta
/// filter (0x03) that libtiff puts in front of it; any other filter is refused by name. The check is
/// verified when it is CRC-32, CRC-64 or SHA-256.
/// </remarks>
internal static class XzCodec {

  private static ReadOnlySpan<byte> _Magic => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];

  private const ulong _FilterDelta = 0x03, _FilterLzma2 = 0x21;

  /// <summary>How many bytes an .xz file unpacks to, by the index at its end.</summary>
  /// <exception cref="InvalidDataException">The file is damaged, or is several streams one behind the other.</exception>
  public static long UnpackedLength(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var end = data.Length;
    while (end >= 4 && data.AsSpan(end - 4, 4).IndexOfAnyExcept((byte)0) < 0)
      end -= 4;
    if (end < 32 || data[end - 2] != (byte)'Y' || data[end - 1] != (byte)'Z' || Crc32.HashToUInt32(data.AsSpan(end - 8, 6)) != BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 12)))
      throw new InvalidDataException("The .xz file does not end with a stream footer.");

    var indexSize = (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 8)) + 1L) * 4;
    var start = end - 12 - indexSize;
    if (start < 12 || data[start] != 0 || Crc32.HashToUInt32(data.AsSpan((int)start, (int)indexSize - 4)) != BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 16)))
      throw new InvalidDataException("The index of the .xz file is damaged.");

    var at = (int)start + 1;
    var records = _Varint(data, ref at, end - 16);
    ulong packed = 12, unpacked = 0;
    for (ulong i = 0; i < records; ++i) {
      packed += (_Varint(data, ref at, end - 16) + 3) & ~3UL;
      unpacked += _Varint(data, ref at, end - 16);
      if (packed > (ulong)start || unpacked > long.MaxValue)
        throw new InvalidDataException("The index of the .xz file is damaged.");
    }

    if (packed != (ulong)start)
      throw new InvalidDataException("An .xz file of several streams is not read.");
    return (long)unpacked;
  }

  /// <summary>Decodes the first stream's blocks into exactly <paramref name="expectedLength"/> bytes.</summary>
  /// <remarks>Output beyond the expected length is not decoded, as libtiff decodes only what a strip holds; less is refused.</remarks>
  public static byte[] Decompress(ReadOnlySpan<byte> data, int expectedLength) {
    if (data.Length < 12 || !data.StartsWith(_Magic))
      throw new InvalidDataException("LZMA data does not start with an .xz stream header.");
    if (data[6] != 0 || (data[7] & 0xF0) != 0 || Crc32.HashToUInt32(data.Slice(6, 2)) != BinaryPrimitives.ReadUInt32LittleEndian(data[8..]))
      throw new InvalidDataException("The .xz stream header is damaged.");

    var check = data[7] & 0x0F;
    var checkSize = check == 0 ? 0 : 4 << ((check - 1) / 3);
    var input = data.ToArray();
    var output = new byte[expectedLength];
    var written = 0;
    var at = 12;
    while (written < expectedLength) {
      if (at >= input.Length)
        throw new InvalidDataException("An .xz stream ends inside its blocks.");
      if (input[at] == 0)
        break; // The index: no further blocks.

      var headerSize = (input[at] + 1) * 4;
      if (headerSize > input.Length - at || Crc32.HashToUInt32(input.AsSpan(at, headerSize - 4)) != BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(at + headerSize - 4)))
        throw new InvalidDataException("An .xz block header is damaged.");

      var flags = input[at + 1];
      if ((flags & 0x3C) != 0)
        throw new InvalidDataException("An .xz block header sets reserved flags.");

      var field = at + 2;
      var fieldEnd = at + headerSize - 4;
      if ((flags & 0x40) != 0)
        _ = _Varint(input, ref field, fieldEnd);
      if ((flags & 0x80) != 0)
        _ = _Varint(input, ref field, fieldEnd);

      var deltaDistance = 0;
      var lzma2 = false;
      for (var f = 0; f <= (flags & 3); ++f) {
        var id = _Varint(input, ref field, fieldEnd);
        var size = _Varint(input, ref field, fieldEnd);
        if (size > (ulong)(fieldEnd - field))
          throw new InvalidDataException("An .xz filter's properties run past its block header.");
        var properties = input.AsSpan(field, (int)size);
        field += (int)size;
        switch (id) {
          case _FilterDelta when size == 1 && !lzma2:
            deltaDistance = properties[0] + 1;
            break;
          case _FilterLzma2 when size == 1 && f == (flags & 3):
            if (Lzma2Decoder.DictionarySize(properties[0]) < 0)
              throw new InvalidDataException("An .xz LZMA2 filter states an impossible dictionary size.");
            lzma2 = true;
            break;
          default:
            throw new InvalidDataException($".xz filter 0x{id:X} is not one this reads: only LZMA2, alone or behind the delta filter.");
        }
      }

      if (!lzma2)
        throw new InvalidDataException("An .xz block does not end its filter chain with LZMA2.");

      var blockStart = written;
      var block = new byte[expectedLength - written];
      var (count, end) = Lzma2Decoder.Decode(input, at + headerSize, input.Length - at - headerSize, block);
      block.AsSpan(0, count).CopyTo(output.AsSpan(written));
      written += count;

      if (deltaDistance > 0)
        for (var i = blockStart; i < written; ++i)
          output[i] += i - blockStart >= deltaDistance ? output[i - deltaDistance] : (byte)0;

      if (written >= expectedLength)
        break;

      // A block that ended on its own: step over its padding and verify its check.
      at = end;
      while ((at & 3) != 0 && at < input.Length)
        ++at;
      if (checkSize > input.Length - at)
        throw new InvalidDataException("An .xz block's check is cut short.");
      _VerifyCheck(check, output.AsSpan(blockStart, count), input.AsSpan(at, checkSize));
      at += checkSize;
    }

    if (written < expectedLength)
      throw new InvalidDataException($"LZMA data unpacks to {written} bytes where {expectedLength} were expected.");

    return output;
  }

  /// <summary>Encodes <paramref name="data"/> as one .xz stream: one LZMA2 block, no check, as libtiff writes by default.</summary>
  public static byte[] Compress(ReadOnlySpan<byte> data) {
    var output = new List<byte>(data.Length / 2 + 64);
    // Stream header, check type none.
    foreach (var b in _Magic)
      output.Add(b);
    output.Add(0);
    output.Add(0);
    _AddUInt32(output, Crc32.HashToUInt32([0, 0]));

    // Block header: size 12, one filter, LZMA2 with a dictionary large enough for the whole input.
    var dictionaryProperty = (byte)0;
    while (dictionaryProperty < 40 && Lzma2Decoder.DictionarySize(dictionaryProperty) < data.Length)
      ++dictionaryProperty;
    byte[] header = [0x02, 0x00, 0x21, 0x01, dictionaryProperty, 0, 0, 0];
    output.AddRange(header);
    _AddUInt32(output, Crc32.HashToUInt32(header));

    var coded = Lzma2Encoder.Encode(data);
    output.AddRange(coded);
    var unpadded = header.Length + 4 + coded.Length;
    while (output.Count % 4 != 0)
      output.Add(0);

    // Index: one record of the block's unpadded and uncompressed sizes.
    var index = new List<byte> { 0 };
    _AddVarint(index, 1);
    _AddVarint(index, (ulong)unpadded);
    _AddVarint(index, (ulong)data.Length);
    while (index.Count % 4 != 0)
      index.Add(0);
    _AddUInt32(index, Crc32.HashToUInt32(index.ToArray()));
    output.AddRange(index);

    // Footer: CRC of the backward size and flags, the backward size, the flags, "YZ".
    var footer = new List<byte>();
    _AddUInt32(footer, (uint)(index.Count / 4 - 1));
    footer.Add(0);
    footer.Add(0);
    _AddUInt32(output, Crc32.HashToUInt32(footer.ToArray()));
    output.AddRange(footer);
    output.Add((byte)'Y');
    output.Add((byte)'Z');
    return [.. output];
  }

  private static void _VerifyCheck(int check, ReadOnlySpan<byte> data, ReadOnlySpan<byte> stored) {
    var ok = check switch {
      0 => true,
      1 => Crc32.HashToUInt32(data) == BinaryPrimitives.ReadUInt32LittleEndian(stored),
      4 => _Crc64(data) == BinaryPrimitives.ReadUInt64LittleEndian(stored),
      10 => System.Security.Cryptography.SHA256.HashData(data).AsSpan().SequenceEqual(stored),
      _ => true, // A check type this does not know is skipped, as xz itself allows.
    };
    if (!ok)
      throw new InvalidDataException("An .xz block's check does not match its data.");
  }

  /// <summary>CRC-64 as .xz uses it: the ECMA-182 polynomial, reflected, all ones in and out.</summary>
  private static ulong _Crc64(ReadOnlySpan<byte> data) {
    const ulong polynomial = 0xC96C5795D7870F42;
    var crc = ulong.MaxValue;
    foreach (var b in data) {
      crc ^= b;
      for (var i = 0; i < 8; ++i)
        crc = (crc & 1) != 0 ? crc >> 1 ^ polynomial : crc >> 1;
    }

    return ~crc;
  }

  private static ulong _Varint(byte[] data, ref int at, int end) {
    ulong value = 0;
    for (var shift = 0; shift < 63; shift += 7) {
      if (at >= end)
        throw new InvalidDataException("An .xz number runs past its field.");
      var b = data[at++];
      value |= (ulong)(b & 0x7F) << shift;
      if ((b & 0x80) == 0)
        return value;
    }

    throw new InvalidDataException("An .xz number is longer than nine bytes.");
  }

  private static void _AddVarint(List<byte> output, ulong value) {
    while (value >= 0x80) {
      output.Add((byte)(value | 0x80));
      value >>= 7;
    }

    output.Add((byte)value);
  }

  private static void _AddUInt32(List<byte> output, uint value) {
    output.Add((byte)value);
    output.Add((byte)(value >> 8));
    output.Add((byte)(value >> 16));
    output.Add((byte)(value >> 24));
  }
}
