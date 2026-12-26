using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.HasselbladFff;

/// <summary>Hasselblad's pair-packed lossless JPEG derivative, converted from RawSpeed and LibRaw.</summary>
internal static class HasselbladLosslessJpeg {

  internal static ushort[] Decode(ReadOnlySpan<byte> data, int width, int height, int shots, int shot) {
    if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
      throw new InvalidDataException("Hasselblad lossless JPEG has no SOI marker.");
    if ((width & 1) != 0)
      throw new InvalidDataException("Hasselblad lossless JPEG must contain complete pixel pairs.");

    var at = 2;
    var precision = 0;
    var component = -1;
    var tables = new HuffmanTable?[4];
    while (at < data.Length) {
      if (data[at++] != 0xff)
        throw new InvalidDataException("Invalid Hasselblad JPEG marker.");
      while (at < data.Length && data[at] == 0xff)
        ++at;
      if (at >= data.Length)
        break;
      var marker = data[at++];
      if (marker == 0xd9)
        break;
      if (data.Length - at < 2)
        throw new InvalidDataException("Truncated Hasselblad JPEG segment.");
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      if (length < 2 || length > data.Length - at)
        throw new InvalidDataException("Invalid Hasselblad JPEG segment length.");
      var segment = data.Slice(at + 2, length - 2);
      at += length;

      switch (marker) {
        case 0xc3:
          if (precision != 0 || segment.Length != 9 || segment[5] != 1 || segment[7] != 0x11 || segment[8] != 0)
            throw new NotSupportedException("Unsupported Hasselblad JPEG frame components.");
          precision = segment[0];
          if (precision is < 2 or > 16 || BinaryPrimitives.ReadUInt16BigEndian(segment[1..]) != height
              || BinaryPrimitives.ReadUInt16BigEndian(segment[3..]) != width)
            throw new InvalidDataException("Hasselblad JPEG frame does not match the sensor dimensions or precision.");
          component = segment[6];
          break;
        case 0xc4:
          while (!segment.IsEmpty) {
            if (segment.Length < 17 || segment[0] >= tables.Length)
              throw new InvalidDataException("Invalid Hasselblad JPEG DC Huffman table.");
            var id = segment[0];
            var count = 0;
            foreach (var n in segment.Slice(1, 16))
              count += n;
            if (count is < 1 or > 17 || segment.Length < 17 + count || tables[id] != null)
              throw new InvalidDataException("Invalid Hasselblad JPEG Huffman table length.");
            tables[id] = new(segment.Slice(1, 16), segment.Slice(17, count));
            segment = segment[(17 + count)..];
          }
          break;
        case 0xdd:
          if (segment.Length != 2 || BinaryPrimitives.ReadUInt16BigEndian(segment) != 0)
            throw new NotSupportedException("Hasselblad JPEG restart intervals are unsupported.");
          break;
        case 0xda:
          if (precision == 0 || segment.Length != 6 || segment[0] != 1 || segment[1] != component
              || (segment[2] & 15) != 0 || (segment[2] >> 4) >= tables.Length
              || tables[segment[2] >> 4] is not { } table)
            throw new InvalidDataException("Invalid Hasselblad JPEG scan header.");
          if (segment[3] > 8 && segment[3] != 11 || segment[4] != 0 || segment[5] != 0)
            throw new NotSupportedException("Unsupported Hasselblad JPEG predictor or point transform.");
          return _DecodeScan(data[at..], width, height, shots, shot, precision, segment[3], table);
        case 0xdb:
          throw new InvalidDataException("Hasselblad lossless JPEG must not contain quantisation tables.");
      }
    }

    throw new InvalidDataException("Hasselblad JPEG has no complete lossless scan.");
  }

  private static ushort[] _DecodeScan(ReadOnlySpan<byte> data, int width, int height, int shots, int shot, int precision, int predictor, HuffmanTable table) {
    // At least one Huffman code bit per sample, plus any difference bits: reject impossible geometry
    // before allocating. A word is little-endian, but bits are consumed most-significant first.
    if ((long)width * height * shots > (long)data.Length * 8)
      throw new InvalidDataException("Hasselblad JPEG scan is too short for the stated sensor.");

    var reader = new WordBits(data);
    var result = new ushort[checked(width * height)];
    var rows = new int[checked(width * 3)];
    Span<int> differences = stackalloc int[shots * 2];
    var shift = shots > 1 ? 1 : 0;
    for (var y = 0; y < height; ++y) {
      var row = rows.AsSpan(y % 3 * width, width);
      var above = rows.AsSpan((y + 1) % 3 * width, width);
      for (var x = 0; x < width; x += 2) {
        for (var s = 0; s < shots; ++s) {
          var first = table.ReadCategory(ref reader);
          var second = table.ReadCategory(ref reader);
          differences[2 * s] = _Difference(ref reader, first);
          differences[2 * s + 1] = _Difference(ref reader, second);
        }

        for (var k = 0; k < 2; ++k) {
          var column = x + k;
          var value = x == 0 ? 1 << (precision - 1) : row[column - 2];
          if (x != 0 && y > 1 && predictor == 11)
            value += above[column] / 2 - above[column - 2] / 2;
          for (var s = 0; s < shots; ++s) {
            value += differences[k * shots + s];
            if (s == shot)
              result[y * width + column] = unchecked((ushort)(value >> shift));
          }
          row[column] = value;
        }
      }
    }

    // H4D-40 and H6D multi-shot bodies end the scan without an EOI marker; LibRaw and RawSpeed stop
    // once every sample is decoded, and the bit reader has already refused a scan that ran out.
    return result;
  }

  private static int _Difference(ref WordBits reader, int category) {
    if (category == 0)
      return 0;
    var value = reader.Read(category);
    if (value == 65535)
      return -32768;
    return value < 1 << (category - 1) ? value - (1 << category) + 1 : value;
  }

  private sealed class HuffmanTable {
    private readonly int[] _first = new int[17];
    private readonly int[] _counts = new int[17];
    private readonly int[] _offsets = new int[17];
    private readonly byte[] _values;

    internal HuffmanTable(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values) {
      this._values = values.ToArray();
      var code = 0;
      var index = 0;
      for (var length = 1; length <= 16; ++length) {
        var count = counts[length - 1];
        if (code + count > 1 << length)
          throw new InvalidDataException("Oversubscribed Hasselblad JPEG Huffman table.");
        this._first[length] = code;
        this._counts[length] = count;
        this._offsets[length] = index;
        code = (code + count) << 1;
        index += count;
      }
      foreach (var value in values)
        if (value > 16)
          throw new InvalidDataException("Invalid Hasselblad JPEG difference category.");
    }

    internal int ReadCategory(ref WordBits reader) {
      var code = 0;
      for (var length = 1; length <= 16; ++length) {
        code = (code << 1) | reader.Read(1);
        var index = code - this._first[length];
        if ((uint)index < (uint)this._counts[length])
          return this._values[this._offsets[length] + index];
      }
      throw new InvalidDataException("Invalid Hasselblad JPEG Huffman code.");
    }
  }

  private ref struct WordBits(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _offset;
    private int _available;
    private ulong _cache;

    internal int BytesConsumed => this._offset;

    internal int Read(int count) {
      if (this._available < count) {
        if (this._data.Length - this._offset < 4)
          throw new InvalidDataException("Truncated Hasselblad JPEG entropy word.");
        this._cache = (this._cache << 32) | BinaryPrimitives.ReadUInt32LittleEndian(this._data[this._offset..]);
        this._offset += 4;
        this._available += 32;
      }
      this._available -= count;
      return (int)((this._cache >> this._available) & ((1UL << count) - 1));
    }
  }
}
