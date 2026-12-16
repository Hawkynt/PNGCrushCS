using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Stargunner;

/// <summary>Byte-pair envelope described in game-flic-variants.md; independent of the inner codec.</summary>
internal static class StargunnerPacking {

  private const int _BLOCK_SIZE = 4096;
  private const int _MAX_PACKED_BLOCK = _BLOCK_SIZE + 256;
  private const int _MAX_EXPANDED_SIZE = 256 * 1024 * 1024;

  internal static bool IsFlic(ReadOnlySpan<byte> data) {
    if (data.Length < 10 || !data[..4].SequenceEqual("PGBP"u8))
      return false;
    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var packedSize = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    if (size < 128 || packedSize is 0 or > _MAX_PACKED_BLOCK)
      return false;

    // Detection receives at most 4096 bytes, potentially less than the first packed block.
    // Only the first fourteen expanded bytes are required to recognise an FLC header.
    Span<byte> prefix = stackalloc byte[14];
    try {
      _ExpandBlock(data.Slice(10, Math.Min(packedSize, data.Length - 10)), prefix, prefixOnly: true);
      return _IsFlicHeader(prefix);
    } catch (InvalidDataException) {
      return false;
    }
  }

  internal static byte[] Unpack(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !data[..4].SequenceEqual("PGBP"u8))
      throw new InvalidDataException("Stargunner PGBP signature or size is missing.");

    var remaining = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (remaining is < 128 or > _MAX_EXPANDED_SIZE)
      throw new InvalidDataException("Stargunner PGBP expanded size is outside 128 bytes to 256 MiB.");

    // Grow only after each validated block, never from an attacker-controlled header alone.
    using var output = new MemoryStream();
    Span<byte> block = stackalloc byte[_BLOCK_SIZE];
    var position = 8;
    while (remaining != 0) {
      var packedSize = _ReadWord(data, ref position);
      if (packedSize is 0 or > _MAX_PACKED_BLOCK || packedSize > data.Length - position)
        throw new InvalidDataException("Stargunner PGBP block has an invalid or truncated size.");
      var length = (int)Math.Min((uint)_BLOCK_SIZE, remaining);
      _ExpandBlock(data.Slice(position, packedSize), block[..length], prefixOnly: false);
      if (position == 10 && !_IsFlicHeader(block[..length]))
        throw new InvalidDataException("Stargunner PGBP resource does not contain an Autodesk FLC header.");

      output.Write(block[..length]);
      position += packedSize;
      remaining -= (uint)length;
    }

    if (position != data.Length)
      throw new InvalidDataException("Stargunner PGBP contains trailing bytes after the declared output.");
    return output.ToArray();
  }

  private static bool _IsFlicHeader(ReadOnlySpan<byte> bytes)
    => BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) == 0xAF12
      && BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]) != 0
      && BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..]) != 0
      && BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]) is 0 or 8 or 15 or 16;

  private static void _ExpandBlock(ReadOnlySpan<byte> input, Span<byte> output, bool prefixOnly) {
    Span<ushort> pairs = stackalloc ushort[256];
    Span<bool> substituted = stackalloc bool[256];
    var position = 0;
    var written = 0;
    while (written < output.Length) {
      substituted.Clear();
      var entry = 0;
      while (entry < 256) {
        var control = _ReadByte(input, ref position);
        var count = control + 1;
        if (control >= 128) {
          entry += control - 127;
          if (entry == 256)
            break;
          count = 1;
        }

        if (entry > 256 - count)
          throw new InvalidDataException("Stargunner PGBP dictionary exceeds 256 entries.");

        for (var i = 0; i < count; ++i, ++entry) {
          var first = _ReadByte(input, ref position);
          if (first == entry)
            continue;
          var second = _ReadByte(input, ref position);
          substituted[entry] = true;
          pairs[entry] = (ushort)((first << 8) | second);
        }
      }

      var tokens = _ReadWord(input, ref position);
      if (tokens == 0)
        throw new InvalidDataException("Stargunner PGBP dictionary group contains no tokens.");

      for (var i = 0; i < tokens; ++i) {
        var symbol = _ReadByte(input, ref position);
        _ExpandSymbol(symbol, pairs, substituted, output, ref written, 0, prefixOnly);
        if (prefixOnly && written == output.Length)
          return;
      }
    }

    if (position != input.Length)
      throw new InvalidDataException("Stargunner PGBP block does not consume its declared packed size.");
  }

  private static void _ExpandSymbol(
    int symbol, ReadOnlySpan<ushort> pairs, ReadOnlySpan<bool> substituted,
    Span<byte> output, ref int written, int depth, bool prefixOnly) {
    if (written == output.Length) {
      if (prefixOnly)
        return;
      throw new InvalidDataException("Stargunner PGBP block expands beyond its declared size.");
    }

    if (!substituted[symbol]) {
      output[written++] = (byte)symbol;
      return;
    }

    // A non-cyclic path has at most 256 distinct dictionary entries.
    if (depth >= 256)
      throw new InvalidDataException("Stargunner PGBP dictionary contains a cyclic expansion.");

    var pair = pairs[symbol];
    _ExpandSymbol(pair >> 8, pairs, substituted, output, ref written, depth + 1, prefixOnly);
    _ExpandSymbol(pair & 255, pairs, substituted, output, ref written, depth + 1, prefixOnly);
  }

  private static byte _ReadByte(ReadOnlySpan<byte> data, ref int position) {
    if (position >= data.Length)
      throw new InvalidDataException("Stargunner PGBP dictionary or token data is truncated.");
    return data[position++];
  }

  private static ushort _ReadWord(ReadOnlySpan<byte> data, ref int position) {
    if (data.Length - position < 2)
      throw new InvalidDataException("Stargunner PGBP length field is truncated.");
    var value = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
    position += 2;
    return value;
  }
}
