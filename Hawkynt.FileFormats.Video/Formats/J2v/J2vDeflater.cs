using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.J2v;

/// <summary>One persistent zlib stream written as the cutscenes' own streams are: a dynamic-Huffman
/// block per flush, each closed by an empty stored block (a sync flush).</summary>
/// <remarks>
/// The original files never contain a stored block with data in it, and na_game_tool's inflater
/// drops the contents of such blocks, so this writer never emits one; a general-purpose zlib
/// chooses them for incompressible stretches. Matches reach back over the whole 32 KiB window,
/// across earlier flushes, as the game's persistent inflater allows.
/// </remarks>
internal sealed class J2vDeflater {

  private const int _WINDOW = 32768;
  private const int _MIN_MATCH = 3;
  private const int _MAX_MATCH = 258;
  private const int _HASH_BITS = 15;
  private const int _MAX_CHAIN = 96;
  private const int _MAX_BITS = 15;

  private static readonly int[] _LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
  private static readonly int[] _LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
  private static readonly int[] _DistanceBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
  private static readonly int[] _DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
  private static readonly int[] _CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

  private readonly List<byte> _history = [];
  private readonly int[] _head = new int[1 << _HASH_BITS];
  private readonly List<int> _previous = [];
  private readonly MemoryStream _output = new();
  private uint _adlerA = 1, _adlerB;
  private ulong _bitBuffer;
  private int _bitCount;
  private bool _started;

  public J2vDeflater() => Array.Fill(this._head, -1);

  /// <summary>Compresses <paramref name="data"/> and returns the bytes of this flush: nothing for
  /// nothing, otherwise (after the stream header the first time) one block and a sync flush.</summary>
  public byte[] Flush(ReadOnlySpan<byte> data) {
    if (data.IsEmpty)
      return [];
    this._Header();
    var start = this._history.Count;
    foreach (var value in data) {
      this._history.Add(value);
      this._adlerA = (this._adlerA + value) % 65521;
      this._adlerB = (this._adlerB + this._adlerA) % 65521;
    }
    this._Block(this._Parse(start), final: false);
    // Sync flush: an empty stored block ending on a byte boundary.
    this._Bits(0, 3);
    this._Align();
    this._output.Write([0, 0, 0xFF, 0xFF]);
    return this._Take();
  }

  /// <summary>Ends the stream: an empty final block and the Adler-32 of everything written.</summary>
  public byte[] Finish() {
    this._Header();
    this._Bits(1, 1);
    this._Bits(1, 2);
    this._Bits(0, 7);
    this._Align();
    Span<byte> adler = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(adler, this._adlerB << 16 | this._adlerA);
    this._output.Write(adler);
    return this._Take();
  }

  private void _Header() {
    if (this._started)
      return;
    this._started = true;
    this._output.Write([0x78, 0xDA]);
  }

  private byte[] _Take() {
    var bytes = this._output.ToArray();
    this._output.SetLength(0);
    return bytes;
  }

  // Greedy matching with one step of lazy evaluation; symbols are (literal or length, distance).
  private List<(int Value, int Distance)> _Parse(int start) {
    var symbols = new List<(int, int)>();
    var history = this._history;
    var end = history.Count;
    var position = start;
    while (position < end) {
      var (length, distance) = this._Match(position, end);
      if (length >= _MIN_MATCH && position + 1 < end) {
        this._Insert(position);
        var (next, _) = this._Match(position + 1, end);
        if (next > length + 1) {
          symbols.Add((history[position], 0));
          ++position;
          continue;
        }
        symbols.Add((length, distance));
        for (var i = 1; i < length; ++i)
          this._Insert(position + i);
        position += length;
        continue;
      }
      if (length >= _MIN_MATCH) {
        symbols.Add((length, distance));
        for (var i = 0; i < length; ++i)
          this._Insert(position + i);
        position += length;
        continue;
      }
      symbols.Add((history[position], 0));
      this._Insert(position);
      ++position;
    }
    return symbols;
  }

  private int _Hash(int position)
    => (int)((uint)(this._history[position] | this._history[position + 1] << 8 | this._history[position + 2] << 16) * 2654435761u >> (32 - _HASH_BITS));

  private void _Insert(int position) {
    while (this._previous.Count <= position)
      this._previous.Add(-1);
    if (position + _MIN_MATCH > this._history.Count)
      return;
    var hash = this._Hash(position);
    this._previous[position] = this._head[hash];
    this._head[hash] = position;
  }

  private (int Length, int Distance) _Match(int position, int end) {
    if (position + _MIN_MATCH > end)
      return (0, 0);
    var history = this._history;
    var limit = Math.Min(_MAX_MATCH, end - position);
    var best = 0;
    var bestDistance = 0;
    var candidate = this._head[this._Hash(position)];
    for (var steps = 0; candidate >= 0 && steps < _MAX_CHAIN; ++steps) {
      var distance = position - candidate;
      if (distance > _WINDOW)
        break;
      if (distance > 0 && history[candidate + best] == history[position + best]) {
        var length = 0;
        while (length < limit && history[candidate + length] == history[position + length])
          ++length;
        if (length > best) {
          best = length;
          bestDistance = distance;
          if (length == limit)
            break;
        }
      }
      candidate = candidate < this._previous.Count ? this._previous[candidate] : -1;
    }
    return (best, bestDistance);
  }

  private void _Block(List<(int Value, int Distance)> symbols, bool final) {
    var literalCounts = new long[286];
    var distanceCounts = new long[30];
    foreach (var (value, distance) in symbols) {
      if (distance == 0) {
        ++literalCounts[value];
        continue;
      }
      ++literalCounts[257 + _Slot(_LengthBase, value)];
      ++distanceCounts[_Slot(_DistanceBase, distance)];
    }
    literalCounts[256] = 1;
    // Two used codes at least in each tree keep every code complete, which strict decoders want.
    _AtLeastTwo(literalCounts);
    _AtLeastTwo(distanceCounts);
    var literalLengths = _Lengths(literalCounts, _MAX_BITS);
    var distanceLengths = _Lengths(distanceCounts, _MAX_BITS);
    var literalCodes = _Codes(literalLengths);
    var distanceCodes = _Codes(distanceLengths);

    var literalUsed = 286;
    while (literalUsed > 257 && literalLengths[literalUsed - 1] == 0)
      --literalUsed;
    var distanceUsed = 30;
    while (distanceUsed > 1 && distanceLengths[distanceUsed - 1] == 0)
      --distanceUsed;
    var all = new byte[literalUsed + distanceUsed];
    Array.Copy(literalLengths, all, literalUsed);
    Array.Copy(distanceLengths, 0, all, literalUsed, distanceUsed);
    var runs = _RunLengths(all);
    var codeLengthCounts = new long[19];
    foreach (var (symbol, _, _) in runs)
      ++codeLengthCounts[symbol];
    _AtLeastTwo(codeLengthCounts);
    var codeLengthLengths = _Lengths(codeLengthCounts, 7);
    var codeLengthCodes = _Codes(codeLengthLengths);
    var codeLengthUsed = 19;
    while (codeLengthUsed > 4 && codeLengthLengths[_CodeLengthOrder[codeLengthUsed - 1]] == 0)
      --codeLengthUsed;

    this._Bits(final ? 1u : 0u, 1);
    this._Bits(2, 2);
    this._Bits((uint)(literalUsed - 257), 5);
    this._Bits((uint)(distanceUsed - 1), 5);
    this._Bits((uint)(codeLengthUsed - 4), 4);
    for (var i = 0; i < codeLengthUsed; ++i)
      this._Bits(codeLengthLengths[_CodeLengthOrder[i]], 3);
    foreach (var (symbol, extra, extraBits) in runs) {
      this._Code(codeLengthCodes[symbol], codeLengthLengths[symbol]);
      if (extraBits > 0)
        this._Bits((uint)extra, extraBits);
    }

    foreach (var (value, distance) in symbols) {
      if (distance == 0) {
        this._Code(literalCodes[value], literalLengths[value]);
        continue;
      }
      var lengthSlot = _Slot(_LengthBase, value);
      this._Code(literalCodes[257 + lengthSlot], literalLengths[257 + lengthSlot]);
      this._Bits((uint)(value - _LengthBase[lengthSlot]), _LengthExtra[lengthSlot]);
      var distanceSlot = _Slot(_DistanceBase, distance);
      this._Code(distanceCodes[distanceSlot], distanceLengths[distanceSlot]);
      this._Bits((uint)(distance - _DistanceBase[distanceSlot]), _DistanceExtra[distanceSlot]);
    }
    this._Code(literalCodes[256], literalLengths[256]);
  }

  private static int _Slot(int[] bases, int value) {
    var slot = bases.Length - 1;
    while (bases[slot] > value)
      --slot;
    return slot;
  }

  private static void _AtLeastTwo(long[] counts) {
    var used = 0;
    foreach (var count in counts)
      if (count > 0)
        ++used;
    for (var i = 0; used < 2 && i < counts.Length; ++i)
      if (counts[i] == 0) {
        counts[i] = 1;
        ++used;
      }
  }

  // Code-length symbols with their extra bits: 16 repeats the previous length 3-6 times,
  // 17 and 18 repeat zero 3-10 and 11-138 times.
  private static List<(int Symbol, int Extra, int ExtraBits)> _RunLengths(byte[] lengths) {
    var runs = new List<(int, int, int)>();
    for (var i = 0; i < lengths.Length;) {
      var value = lengths[i];
      var run = 1;
      while (i + run < lengths.Length && lengths[i + run] == value)
        ++run;
      i += run;
      if (value == 0) {
        while (run >= 11) {
          var take = Math.Min(run, 138);
          runs.Add((18, take - 11, 7));
          run -= take;
        }
        if (run >= 3) {
          runs.Add((17, run - 3, 3));
          run = 0;
        }
        for (; run > 0; --run)
          runs.Add((0, 0, 0));
        continue;
      }
      runs.Add((value, 0, 0));
      --run;
      while (run >= 3) {
        var take = Math.Min(run, 6);
        runs.Add((16, take - 3, 2));
        run -= take;
      }
      for (; run > 0; --run)
        runs.Add((value, 0, 0));
    }
    return runs;
  }

  // Huffman lengths no longer than the limit: halving the counts until the tree fits.
  private static byte[] _Lengths(long[] counts, int limit) {
    var working = (long[])counts.Clone();
    while (true) {
      var lengths = _Huffman(working);
      var longest = 0;
      foreach (var length in lengths)
        longest = Math.Max(longest, length);
      if (longest <= limit)
        return lengths;
      for (var i = 0; i < working.Length; ++i)
        if (working[i] > 0)
          working[i] = (working[i] + 1) / 2;
    }
  }

  private static byte[] _Huffman(long[] counts) {
    var lengths = new byte[counts.Length];
    var queue = new PriorityQueue<int, (long, int)>();
    var parent = new List<int>();
    var order = 0;
    for (var i = 0; i < counts.Length; ++i)
      if (counts[i] > 0) {
        parent.Add(-1);
        queue.Enqueue(parent.Count - 1, (counts[i], order++));
      }
    var leaves = parent.Count;
    var symbolOf = new int[leaves];
    for (int i = 0, leaf = 0; i < counts.Length; ++i)
      if (counts[i] > 0)
        symbolOf[leaf++] = i;
    while (queue.Count > 1) {
      queue.TryDequeue(out var a, out var pa);
      queue.TryDequeue(out var b, out var pb);
      parent.Add(-1);
      var node = parent.Count - 1;
      parent[a] = node;
      parent[b] = node;
      queue.Enqueue(node, (pa.Item1 + pb.Item1, order++));
    }
    for (var leaf = 0; leaf < leaves; ++leaf) {
      var depth = 0;
      for (var node = leaf; parent[node] >= 0; node = parent[node])
        ++depth;
      lengths[symbolOf[leaf]] = (byte)depth;
    }
    return lengths;
  }

  // Canonical codes, bit-reversed so they can be written least significant bit first.
  private static uint[] _Codes(byte[] lengths) {
    var count = new int[_MAX_BITS + 2];
    foreach (var length in lengths)
      ++count[length];
    count[0] = 0;
    var next = new uint[_MAX_BITS + 2];
    uint code = 0;
    for (var bits = 1; bits <= _MAX_BITS; ++bits) {
      code = (code + (uint)count[bits - 1]) << 1;
      next[bits] = code;
    }
    var codes = new uint[lengths.Length];
    for (var symbol = 0; symbol < lengths.Length; ++symbol) {
      var length = lengths[symbol];
      if (length == 0)
        continue;
      var value = next[length]++;
      uint reversed = 0;
      for (var i = 0; i < length; ++i)
        reversed |= ((value >> i) & 1) << (length - 1 - i);
      codes[symbol] = reversed;
    }
    return codes;
  }

  private void _Code(uint code, int length) => this._Bits(code, length);

  private void _Bits(uint value, int count) {
    if (count == 0)
      return;
    this._bitBuffer |= (ulong)value << this._bitCount;
    this._bitCount += count;
    while (this._bitCount >= 8) {
      this._output.WriteByte((byte)this._bitBuffer);
      this._bitBuffer >>= 8;
      this._bitCount -= 8;
    }
  }

  private void _Align() {
    if (this._bitCount > 0)
      this._Bits(0, 8 - this._bitCount);
  }
}
