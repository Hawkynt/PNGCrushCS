using System;
using System.IO;

namespace FileFormat.Xanth;

/// <summary>PKWARE DCL token reader for Legend pictures. See THIRD-PARTY-NOTICE.Blast.txt.</summary>
internal static class XanthDcl {

  // Fixed code-length runs from zlib's blast reference, not ZIP method 6.
  private static readonly int[] _LITERALS = _BuildCodes([
    11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8,
    9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12, 11, 7, 9, 11, 12, 6, 7, 22, 5,
    7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12,
    8, 12, 5, 38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27,
    44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12, 45, 12, 61, 12, 45,
    44, 173,
  ]);

  private static readonly int[] _LENGTHS = _BuildCodes([2, 35, 36, 53, 38, 23]);
  private static readonly int[] _DISTANCES = _BuildCodes([2, 20, 53, 230, 247, 151, 248]);

  private static ReadOnlySpan<int> _LengthBases => [3, 2, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264];

  /// <summary>Validates the terminated token stream and reports its expanded size without producing bytes.</summary>
  internal static long Validate(ReadOnlySpan<byte> payload) => _Walk(payload, default, false);

  /// <summary>Expands one complete DCL stream into a destination of exactly the expected size.</summary>
  internal static void Decode(ReadOnlySpan<byte> payload, Span<byte> destination) {
    if (_Walk(payload, destination, true) != destination.Length)
      throw new InvalidDataException("Xanth DCL picture has an incorrect expanded size.");
  }

  private static long _Walk(ReadOnlySpan<byte> payload, Span<byte> destination, bool write) {
    if (!XanthContainer.HasDclHeader(payload))
      throw new InvalidDataException("Xanth DCL picture has an invalid compression header.");

    var codedLiterals = payload[0] == 1;
    var dictionaryBits = payload[1];
    var bits = new _Bits(payload[2..]);
    long produced = 0;
    while (true) {
      if (bits.Read(1) == 0) {
        var literal = codedLiterals ? _Symbol(ref bits, _LITERALS) : bits.Read(8);
        if (write) {
          if (produced >= destination.Length)
            throw new InvalidDataException("Xanth DCL literal exceeds the picture size.");
          destination[(int)produced] = (byte)literal;
        }
        ++produced;
        continue;
      }

      var lengthCode = _Symbol(ref bits, _LENGTHS);
      var length = _LengthBases[lengthCode] + bits.Read(Math.Max(0, lengthCode - 7));
      if (length == 519)
        return produced;

      var extraDistanceBits = length == 2 ? 2 : dictionaryBits;
      var distance = (_Symbol(ref bits, _DISTANCES) << extraDistanceBits) + bits.Read(extraDistanceBits) + 1;
      if (distance > produced)
        throw new InvalidDataException("Xanth DCL match refers to bytes before the start of the picture.");

      if (write) {
        if (produced + length > destination.Length)
          throw new InvalidDataException("Xanth DCL match exceeds the picture size.");

        var target = (int)produced;
        for (var i = 0; i < length; ++i)
          destination[target + i] = destination[target + i - distance];
      }

      produced += length;
    }
  }

  private static int _Symbol(ref _Bits bits, int[] table) {
    // The leading sentinel distinguishes identical code values of different lengths.
    var key = 1;
    while (key < table.Length / 2) {
      key = (key << 1) | (bits.Read(1) ^ 1);
      if (table[key] != 0)
        return table[key] - 1;
    }

    throw new InvalidDataException("Xanth DCL picture contains an invalid Huffman code.");
  }

  private static int[] _BuildCodes(ReadOnlySpan<byte> runs) {
    Span<int> lengths = stackalloc int[256];
    Span<int> counts = stackalloc int[14];
    counts.Clear();
    var size = 0;
    var maximum = 0;
    foreach (var run in runs) {
      var length = run & 15;
      var repeat = (run >> 4) + 1;
      lengths.Slice(size, repeat).Fill(length);
      size += repeat;
      counts[length] += repeat;
      maximum = Math.Max(maximum, length);
    }

    Span<int> next = stackalloc int[14];
    next[0] = 0;
    for (var length = 1; length <= maximum; ++length)
      next[length] = (next[length - 1] + counts[length - 1]) << 1;

    var table = new int[1 << (maximum + 1)];
    for (var symbol = 0; symbol < size; ++symbol) {
      var length = lengths[symbol];
      table[(1 << length) | next[length]++] = symbol + 1;
    }

    return table;
  }

  private ref struct _Bits {
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;
    private uint _buffer;
    private int _available;

    public _Bits(ReadOnlySpan<byte> data) => this._data = data;

    public int Read(int count) {
      while (this._available < count) {
        if (this._offset == this._data.Length)
          throw new InvalidDataException("Xanth DCL picture ends before its terminating code.");

        this._buffer |= (uint)this._data[this._offset++] << this._available;
        this._available += 8;
      }

      var value = (int)(this._buffer & ((1u << count) - 1));
      this._buffer >>= count;
      this._available -= count;
      return value;
    }
  }
}
