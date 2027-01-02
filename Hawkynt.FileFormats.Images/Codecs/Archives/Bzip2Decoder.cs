using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Archives;

/// <summary>Unpacks bzip2 streams.</summary>
/// <remarks>
/// The steps are those of the decoder of CompressionWorkbench (same author, LGPL-3.0-or-later), on arrays of a fixed size:
/// a block holds at most 900000 bytes before the run lengths are undone.
/// </remarks>
internal static class Bzip2Decoder {

  private const ulong _BLOCK = 0x314159265359, _END = 0x177245385090;
  private const int _GROUP = 50, _LONGEST_CODE = 20, _MOST_SYMBOLS = 258;

  /// <summary>Whether data starts as a bzip2 stream does.</summary>
  public static bool IsStream(ReadOnlySpan<byte> data)
    => data.Length >= 14 && data.StartsWith("BZh"u8) && data[3] is >= (byte)'1' and <= (byte)'9'
      && (BinaryPrimitives.ReadUInt64BigEndian(data[4..]) >> 16) is _BLOCK or _END;

  /// <summary>Unpacks every stream in <paramref name="data"/>.</summary>
  /// <param name="data">The packed bytes.</param>
  /// <param name="limit">The most bytes that may come out.</param>
  public static byte[] Decompress(ReadOnlyMemory<byte> data, int limit) {
    using var output = new MemoryStream();
    var bits = new _Bits(data);
    do {
      if (!IsStream(data.Span[bits.Position..]))
        throw new InvalidDataException("The data is not bzip2.");

      var blockSize = (data.Span[bits.Position + 3] - '0') * 100000;
      bits.Position += 4;
      for (uint combined = 0;;) {
        var magic = (ulong)bits.Read(24) << 24 | bits.Read(24);
        var stated = bits.Read(16) << 16 | bits.Read(16);
        if (magic == _END) {
          if (stated != combined)
            throw new InvalidDataException("The checksum of the bzip2 stream does not match.");
          break;
        }

        if (magic != _BLOCK)
          throw new InvalidDataException("A bzip2 block does not start where it should.");

        var checksum = _ReadBlock(bits, blockSize, output, limit);
        if (checksum != stated)
          throw new InvalidDataException("The checksum of a bzip2 block does not match.");
        combined = (combined << 1 | combined >> 31) ^ checksum;
      }

      bits.AlignToByte();
    } while (IsStream(data.Span[bits.Position..]));

    return output.ToArray();
  }

  private static uint _ReadBlock(_Bits bits, int blockSize, MemoryStream output, int limit) {
    if (bits.Read(1) != 0)
      throw new InvalidDataException("Randomised bzip2 blocks, which no program has written since 1999, are not read.");

    var origin = (int)bits.Read(24);
    Span<byte> alphabet = stackalloc byte[256];
    var used = 0;
    var groups = bits.Read(16);
    for (var i = 0; i < 16; ++i)
      if ((groups & 0x8000u >> i) != 0) {
        var members = bits.Read(16);
        for (var j = 0; j < 16; ++j)
          if ((members & 0x8000u >> j) != 0)
            alphabet[used++] = (byte)(i << 4 | j);
      }

    var tableCount = (int)bits.Read(3);
    var selectorCount = (int)bits.Read(15);
    if (used == 0 || tableCount is < 2 or > 6 || selectorCount == 0)
      throw new InvalidDataException("The tables of a bzip2 block are damaged.");

    var selectors = new byte[selectorCount];
    Span<byte> order = [0, 1, 2, 3, 4, 5];
    for (var i = 0; i < selectorCount; ++i) {
      var place = 0;
      while (bits.Read(1) != 0)
        if (++place >= tableCount)
          throw new InvalidDataException("The tables of a bzip2 block are damaged.");
      selectors[i] = _ToFront(order, place);
    }

    var symbolCount = used + 2;
    var tables = new _Table[tableCount];
    Span<byte> lengths = stackalloc byte[_MOST_SYMBOLS];
    for (var t = 0; t < tableCount; ++t) {
      var length = (int)bits.Read(5);
      for (var s = 0; s < symbolCount; ++s) {
        while (true) {
          if (length is < 1 or > _LONGEST_CODE)
            throw new InvalidDataException("The tables of a bzip2 block are damaged.");
          if (bits.Read(1) == 0)
            break;
          length += bits.Read(1) == 0 ? 1 : -1;
        }

        lengths[s] = (byte)length;
      }

      tables[t] = new(lengths[..symbolCount]);
    }

    // The symbols: runs of the byte at the front, or the place of the next byte in the list.
    var data = new byte[blockSize];
    var count = 0;
    var end = used + 1;
    long run = 0, weight = 1;
    for (var n = 0;; ++n) {
      if (n / _GROUP >= selectorCount)
        throw new InvalidDataException("A bzip2 block does not end.");

      var symbol = tables[selectors[n / _GROUP]].Decode(bits);
      if (symbol <= 1) {
        run += weight << symbol;
        weight <<= 1;
        if (run > blockSize - count)
          throw new InvalidDataException("A bzip2 block is larger than its stream allows.");
        continue;
      }

      data.AsSpan(count, (int)run).Fill(alphabet[0]);
      count += (int)run;
      (run, weight) = (0, 1);
      if (symbol == end)
        break;
      if (count == blockSize)
        throw new InvalidDataException("A bzip2 block is larger than its stream allows.");
      data[count++] = _ToFront(alphabet, symbol - 1);
    }

    if (origin >= count)
      throw new InvalidDataException("A bzip2 block points outside itself.");
    return _Unsort(data.AsSpan(0, count), origin, output, limit);
  }

  private static byte _ToFront(Span<byte> list, int place) {
    var value = list[place];
    list[..place].CopyTo(list[1..]);
    return list[0] = value;
  }

  /// <summary>Undoes the sorting and the runs in front of it, and returns the checksum of what comes out.</summary>
  private static uint _Unsort(ReadOnlySpan<byte> sorted, int origin, MemoryStream output, int limit) {
    Span<int> starts = stackalloc int[257];
    foreach (var value in sorted)
      ++starts[value + 1];
    for (var i = 1; i < 257; ++i)
      starts[i] += starts[i - 1];
    var next = new int[sorted.Length];
    for (var i = 0; i < sorted.Length; ++i)
      next[starts[sorted[i]]++] = i;

    var checksum = uint.MaxValue;
    var at = next[origin];
    var (last, same) = (-1, 0);
    for (var i = 0; i < sorted.Length; ++i, at = next[at]) {
      var value = sorted[at];
      var times = 1;
      if (same == 4)
        (times, same) = (value, 0);
      else {
        same = value == last ? same + 1 : 1;
        last = value;
      }

      if (output.Length + times > limit)
        throw new InvalidDataException($"The bzip2 data unpacks to more than {limit} bytes.");
      for (var j = 0; j < times; ++j) {
        output.WriteByte((byte)last);
        checksum = checksum << 8 ^ _checksums[checksum >> 24 ^ (uint)last];
      }

      if (same == 0)
        last = -1; // the count of a run is behind us: the next byte starts a new one
    }

    return ~checksum;
  }

  private static readonly uint[] _checksums = _Checksums();

  private static uint[] _Checksums() {
    var result = new uint[256];
    for (var i = 0u; i < 256; ++i) {
      var value = i << 24;
      for (var bit = 0; bit < 8; ++bit)
        value = value << 1 ^ ((value & 0x80000000) != 0 ? 0x04C11DB7u : 0);
      result[i] = value;
    }

    return result;
  }

  /// <summary>A code whose symbols are ordered by the length of their codes.</summary>
  private sealed class _Table {
    private readonly int[] _first = new int[_LONGEST_CODE + 2], _start = new int[_LONGEST_CODE + 2], _count = new int[_LONGEST_CODE + 2];
    private readonly ushort[] _symbols;

    public _Table(ReadOnlySpan<byte> lengths) {
      this._symbols = new ushort[lengths.Length];
      foreach (var length in lengths)
        ++this._count[length];
      var (code, at) = (0, 0);
      for (var length = 1; length <= _LONGEST_CODE; ++length) {
        (this._first[length], this._start[length]) = (code, at);
        for (var s = 0; s < lengths.Length; ++s)
          if (lengths[s] == length)
            this._symbols[at++] = (ushort)s;
        code = (code + this._count[length]) << 1;
      }
    }

    public int Decode(_Bits bits) {
      var code = 0;
      for (var length = 1; length <= _LONGEST_CODE; ++length) {
        code = code << 1 | (int)bits.Read(1);
        var place = code - this._first[length];
        if (place >= 0 && place < this._count[length])
          return this._symbols[this._start[length] + place];
      }

      throw new InvalidDataException("A bzip2 block uses a code that is not in its table.");
    }
  }

  private sealed class _Bits(ReadOnlyMemory<byte> data) {
    private uint _held;
    private int _left;

    public int Position { get; set; }

    public uint Read(int count) {
      while (this._left < count) {
        if (this.Position >= data.Length)
          throw new InvalidDataException("The bzip2 data ends too early.");
        this._held = this._held << 8 | data.Span[this.Position++];
        this._left += 8;
      }

      this._left -= count;
      return this._held >> this._left & (1u << count) - 1;
    }

    public void AlignToByte() => this._left = 0;
  }
}
