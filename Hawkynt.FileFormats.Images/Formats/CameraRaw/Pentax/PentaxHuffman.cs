using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Lossless Pentax predictive Huffman samples (TIFF compression 65535).</summary>
internal static class PentaxHuffman {

  private const int _PrefixBits = 12;

  // RawSpeed's legacy table: counts by code length, then categories in canonical order.
  private static ReadOnlySpan<byte> _LegacyCounts => [0, 2, 3, 1, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0];
  private static ReadOnlySpan<byte> _LegacyCategories => [3, 4, 2, 5, 1, 6, 0, 7, 8, 9, 10, 11, 12];

  /// <summary>Build a direct 12-bit prefix lookup, with code length and difference category.</summary>
  internal static ushort[] Table(ReadOnlySpan<byte> metadata, bool littleEndian, bool hasMetadata) {
    var table = new ushort[1 << _PrefixBits];
    if (!hasMetadata) {
      var code = 0;
      var symbol = 0;
      for (var length = 1; length <= _PrefixBits; ++length) {
        for (var i = 0; i < _LegacyCounts[length - 1]; ++i)
          _Add(table, code++ << (_PrefixBits - length), length, _LegacyCategories[symbol++]);
        code <<= 1;
      }
      return table;
    }

    if (metadata.Length < 14)
      throw new InvalidDataException("Pentax Huffman table header is truncated.");

    var count = _ReadWord(metadata, littleEndian) + 12;
    if (count > 15 || metadata.Length < 14 + 3 * count)
      throw new InvalidDataException("Pentax Huffman table has an invalid or truncated symbol count.");

    for (var symbol = 0; symbol < count; ++symbol) {
      var prefix = _ReadWord(metadata[(14 + 2 * symbol)..], littleEndian);
      var length = metadata[14 + 2 * count + symbol];
      _Add(table, prefix, length, symbol);
    }

    return table;
  }

  private static ushort _ReadWord(ReadOnlySpan<byte> bytes, bool littleEndian)
    => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

  private static void _Add(Span<ushort> table, int prefix, int length, int symbol) {
    if (length is < 1 or > _PrefixBits || prefix >= table.Length)
      throw new InvalidDataException("Pentax Huffman table contains an invalid prefix or length.");

    var size = 1 << (_PrefixBits - length);
    if ((prefix & (size - 1)) != 0)
      throw new InvalidDataException("Pentax Huffman table contains an unaligned prefix.");

    var value = (ushort)((length << 8) | symbol);
    for (var i = prefix; i < prefix + size; ++i) {
      if (table[i] != 0)
        throw new InvalidDataException("Pentax Huffman table contains overlapping prefixes.");
      table[i] = value;
    }
  }

  internal static ushort[] Decode(ReadOnlySpan<byte> compressed, int width, int height, int precision, ushort[] table) {
    var pixels = (long)width * height;
    if (width is <= 0 or > 8384 || height is <= 0 or > 6208 || pixels > 8L * compressed.Length || precision is not (12 or 14))
      throw new InvalidDataException($"Invalid Pentax sensor geometry, precision or strip length: {width} x {height}, {precision} bits.");

    var result = new ushort[(int)pixels];
    var bits = new BitStream(compressed);
    var limit = (1 << precision) - 1;
    for (var y = 0; y < height; ++y) {
      for (var x = 0; x < width; ++x) {
        var index = y * width + x;
        var predictor = x >= 2 ? result[index - 2] : y >= 2 ? result[index - 2 * width] : 0;
        var entry = table[bits.PeekPrefix()];
        var length = entry >> 8;
        if (length == 0)
          throw new InvalidDataException("Invalid Pentax Huffman prefix.");

        bits.Read(length);
        var category = entry & 255;
        var delta = bits.Read(category);
        if (category != 0 && delta < 1 << (category - 1))
          delta -= (1 << category) - 1;

        var sample = predictor + delta;
        if ((uint)sample > (uint)limit)
          throw new InvalidDataException($"Pentax sample out of range at ({x}, {y}).");
        result[index] = (ushort)sample;
      }
    }

    return result;
  }

  /// <summary>The raw MSB-first entropy stream; lookahead is padded only for prefix lookup,
  /// never when consuming bits. No JPEG marker handling or byte stuffing applies.</summary>
  private ref struct BitStream {
    private readonly ReadOnlySpan<byte> _source;

    public BitStream(ReadOnlySpan<byte> source) => this._source = source;

    private int _offset;
    private uint _buffer;
    private int _available;

    private void _Fill(int count) {
      while (this._available < count && this._offset < this._source.Length) {
        this._buffer = (this._buffer << 8) | this._source[this._offset++];
        this._available += 8;
      }
    }

    public int PeekPrefix() {
      this._Fill(_PrefixBits);
      return (int)(this._available >= _PrefixBits
        ? this._buffer >> (this._available - _PrefixBits)
        : this._buffer << (_PrefixBits - this._available)) & ((1 << _PrefixBits) - 1);
    }

    public int Read(int count) {
      if (count == 0)
        return 0;
      this._Fill(count);
      if (this._available < count)
        throw new InvalidDataException("Pentax Huffman entropy stream is truncated.");
      this._available -= count;
      return (int)(this._buffer >> this._available) & ((1 << count) - 1);
    }
  }
}
