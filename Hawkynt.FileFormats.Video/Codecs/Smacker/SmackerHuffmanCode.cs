using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Smacker;

/// <summary>
/// A length-limited Huffman code over an arbitrary set of symbols, laid out the way Smacker's packed
/// trees state one: a pre-order walk in which the zero branch always comes first, so the leaves meet
/// in that walk are the canonical codes in increasing order.
/// </summary>
/// <remarks>
/// <b>Why canonical codes fit the packed form exactly.</b> A packed tree states no code values at all,
/// only the shape: each leaf's code is the path to it, zero to the left. Codes assigned canonically —
/// shortest first, ties by symbol, each the previous one plus one and shifted left as the length grows —
/// are in lexicographic order, so walking them in that order and splitting on one bit a level rebuilds
/// precisely the tree whose paths they are. FFmpeg, which rebuilds its byte-tree lookups from the leaf
/// depths in walk order rather than from the walk itself, arrives at the same codes for the same reason.
/// <para/>
/// <b>Length limit.</b> The lengths come from an ordinary Huffman merge; where that produces a code
/// longer than the caller allows, every count is halved (never below one) and the merge run again,
/// which flattens the skew that made the code long. A code of one symbol has length zero: a tree that is
/// a single leaf, which decoders read without consuming a bit.
/// </remarks>
internal sealed class SmackerHuffmanCode {

  private readonly int[] _symbols;
  private readonly int[] _lengths;
  private readonly uint[] _codes;
  private readonly Dictionary<int, int> _indexBySymbol;

  private SmackerHuffmanCode(int[] symbols, int[] lengths, uint[] codes) {
    this._symbols = symbols;
    this._lengths = lengths;
    this._codes = codes;
    this._indexBySymbol = new(symbols.Length);
    for (var i = 0; i < symbols.Length; ++i)
      this._indexBySymbol[symbols[i]] = i;
  }

  /// <summary>How many leaves the tree has.</summary>
  internal int LeafCount => this._symbols.Length;

  /// <summary>How many slots the packed tree takes once unpacked: every leaf and every internal
  /// node.</summary>
  internal int NodeCount => 2 * this._symbols.Length - 1;

  /// <summary>The longest code, in bits.</summary>
  internal int LongestCode {
    get {
      var longest = 0;
      foreach (var length in this._lengths)
        longest = Math.Max(longest, length);
      return longest;
    }
  }

  /// <summary>Builds the code for every symbol with a non-zero count.</summary>
  /// <param name="counts">How often each symbol is coded; zero-count symbols get no leaf.</param>
  /// <param name="longest">The longest code allowed.</param>
  internal static SmackerHuffmanCode Build(IReadOnlyDictionary<int, long> counts, int longest) {
    var symbols = new List<int>();
    foreach (var (symbol, count) in counts)
      if (count > 0)
        symbols.Add(symbol);

    if (symbols.Count == 0)
      throw new ArgumentException("A Huffman code needs at least one symbol.", nameof(counts));
    if (symbols.Count > 1L << Math.Min(longest, 30))
      throw new ArgumentOutOfRangeException(nameof(longest), longest,
        $"{symbols.Count} symbols cannot all have codes of {longest} bits or fewer.");

    symbols.Sort();
    var weights = new long[symbols.Count];
    for (var i = 0; i < weights.Length; ++i)
      weights[i] = counts[symbols[i]];

    int[] lengths;
    for (;;) {
      lengths = _Lengths(weights);
      var max = 0;
      foreach (var length in lengths)
        max = Math.Max(max, length);
      if (max <= longest)
        break;

      for (var i = 0; i < weights.Length; ++i)
        weights[i] = Math.Max(1, weights[i] >> 1);
    }

    // Canonical order: shortest first, ties by symbol.
    var order = new int[symbols.Count];
    for (var i = 0; i < order.Length; ++i)
      order[i] = i;
    Array.Sort(order, (a, b) => lengths[a] != lengths[b] ? lengths[a].CompareTo(lengths[b]) : symbols[a].CompareTo(symbols[b]));

    var sortedSymbols = new int[order.Length];
    var sortedLengths = new int[order.Length];
    var codes = new uint[order.Length];
    uint code = 0;
    var previousLength = order.Length == 0 ? 0 : lengths[order[0]];
    for (var i = 0; i < order.Length; ++i) {
      var length = lengths[order[i]];
      if (i > 0) {
        ++code;
        code <<= length - previousLength;
      }

      previousLength = length;
      sortedSymbols[i] = symbols[order[i]];
      sortedLengths[i] = length;
      codes[i] = code;
    }

    return new(sortedSymbols, sortedLengths, codes);
  }

  /// <summary>Whether <paramref name="symbol"/> has a leaf.</summary>
  internal bool Contains(int symbol) => this._indexBySymbol.ContainsKey(symbol);

  /// <summary>The length of <paramref name="symbol"/>'s code, or -1 where it has no leaf.</summary>
  internal int LengthOf(int symbol) => this._indexBySymbol.TryGetValue(symbol, out var index) ? this._lengths[index] : -1;

  /// <summary>Writes <paramref name="symbol"/>'s code.</summary>
  internal void Write(SmackerBitWriter writer, int symbol) {
    var index = this._indexBySymbol[symbol];
    writer.WriteCode(this._codes[index], this._lengths[index]);
  }

  /// <summary>Writes the tree as the packed pre-order walk: a one bit for an internal node, whose zero
  /// branch and then one branch follow, or a zero bit for a leaf, whose value
  /// <paramref name="writeLeaf"/> then writes.</summary>
  internal void WriteShape(SmackerBitWriter writer, Action<int> writeLeaf)
    => this._WriteSubtree(writer, writeLeaf, 0, this._symbols.Length, 0);

  private void _WriteSubtree(SmackerBitWriter writer, Action<int> writeLeaf, int first, int end, int depth) {
    if (end - first == 1 && this._lengths[first] == depth) {
      writer.WriteBit(0);
      writeLeaf(this._symbols[first]);
      return;
    }

    // Every code in [first, end) shares its first `depth` bits; the ones whose next bit is zero come
    // first in canonical order, so the split is where that bit turns to one.
    var split = first;
    while (split < end && ((this._codes[split] >> (this._lengths[split] - depth - 1)) & 1) == 0)
      ++split;

    writer.WriteBit(1);
    this._WriteSubtree(writer, writeLeaf, first, split, depth + 1);
    this._WriteSubtree(writer, writeLeaf, split, end, depth + 1);
  }

  /// <summary>Plain Huffman merge; answers each symbol's depth.</summary>
  private static int[] _Lengths(long[] weights) {
    var count = weights.Length;
    var lengths = new int[count];
    if (count == 1)
      return lengths;

    // Nodes 0..count-1 are leaves, the rest internal; parent links give the depths afterwards.
    var parent = new int[2 * count - 1];
    var queue = new PriorityQueue<int, (long Weight, int Order)>(count);
    var weight = new long[2 * count - 1];
    for (var i = 0; i < count; ++i) {
      weight[i] = weights[i];
      queue.Enqueue(i, (weights[i], i));
    }

    var next = count;
    while (queue.Count > 1) {
      var a = queue.Dequeue();
      var b = queue.Dequeue();
      weight[next] = weight[a] + weight[b];
      parent[a] = next;
      parent[b] = next;
      queue.Enqueue(next, (weight[next], next));
      ++next;
    }

    var depth = new int[2 * count - 1];
    for (var node = next - 2; node >= 0; --node)
      depth[node] = depth[parent[node]] + 1;

    Array.Copy(depth, lengths, count);
    return lengths;
  }
}
