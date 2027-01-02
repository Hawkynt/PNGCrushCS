using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Xan;

/// <summary>The Huffman coded run codes 0 to 21 of a Wing Commander III picture, read one after the other.</summary>
/// <remarks>Reading is converted from FFmpeg's <c>libavcodec/xan.c</c> (LGPL-2.1-or-later); writing is new.</remarks>
internal ref struct XanCodes {

  /// <summary>The value that ends the codes, and the number of those before it.</summary>
  public const int End = 22;

  private readonly ReadOnlySpan<byte> _table;
  private readonly ReadOnlySpan<byte> _bits;
  private readonly int _nodes;
  private long _at;

  public XanCodes(ReadOnlySpan<byte> segment) {
    if (segment.IsEmpty || segment.Length < 1 + 2 * segment[0])
      throw new InvalidDataException("A Xan picture ends within its code table.");

    this._nodes = segment[0];
    this._table = segment.Slice(1, 2 * this._nodes);
    this._bits = segment[(1 + 2 * this._nodes)..];
  }

  /// <summary>The next code, or <see cref="End"/>.</summary>
  public int Next() {
    var node = this._nodes + End;
    while (node > End) {
      if (this._at >> 3 >= this._bits.Length)
        throw new InvalidDataException("A Xan picture ends within its codes.");

      var bit = this._bits[(int)(this._at >> 3)] >> (int)(this._at & 7) & 1;
      ++this._at;
      var index = node - (End + 1) + bit * this._nodes;
      node = index < this._table.Length ? this._table[index] : throw new InvalidDataException("A Xan code table points outside itself.");
    }

    return node;
  }

  /// <summary>Writes table, codes and end. All 22 codes are in the table, used or not, as in the films of the game.</summary>
  public static byte[] Write(ReadOnlySpan<byte> codes) {
    // Each code is counted once more than it occurs, so that none is left without a place. Joined nodes get the numbers
    // from 23 on, in the order in which they are made, and so the root gets the last one.
    Span<int> counts = stackalloc int[End + 1];
    counts.Fill(1);
    foreach (var code in codes)
      ++counts[code];

    var open = new PriorityQueue<int, (long Count, int Node)>();
    var total = new long[2 * End + 1];
    for (var i = 0; i <= End; ++i)
      open.Enqueue(i, (total[i] = counts[i], i));

    Span<byte> table = stackalloc byte[2 * End];
    var paths = new (uint Bits, int Length)[2 * End + 1];
    for (var node = End + 1; node <= 2 * End; ++node) {
      var (zero, one) = (open.Dequeue(), open.Dequeue());
      table[node - End - 1] = (byte)zero;
      table[node - 1] = (byte)one;
      open.Enqueue(node, (total[node] = total[zero] + total[one], node));
    }

    for (var node = 2 * End; node > End; --node) {
      var (bits, length) = paths[node];
      paths[table[node - End - 1]] = (bits, length + 1);
      paths[table[node - 1]] = (bits | 1u << length, length + 1);
    }

    List<byte> output = [End, .. table];
    var (pending, held) = (0UL, 0);
    for (var i = 0; i <= codes.Length; ++i) {
      var (bits, length) = paths[i < codes.Length ? codes[i] : End];
      pending |= (ulong)bits << held;
      for (held += length; held >= 8; held -= 8, pending >>= 8)
        output.Add((byte)pending);
    }

    if (held > 0)
      output.Add((byte)pending);

    return [.. output];
  }
}
