using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Smacker;

/// <summary>
/// The writing half of <see cref="SmackerSymbolTable"/>: gathers every sixteen-bit value one of the four
/// tables will code over a whole file, builds the tree and its two byte sub-trees from those counts, writes
/// them in the packed form, and then codes the values themselves.
/// </summary>
/// <remarks>
/// <b>The three-entry cache is modelled, not avoided.</b> A decoder keeps the last three distinct values a
/// table produced in three of the tree's leaves — the ones whose stated value equals one of the three
/// markers — and rewrites them after every symbol. A value sitting in the cache can therefore be sent by
/// that leaf's code instead of its own, and a value that is only ever met while it is cached needs no leaf
/// of its own at all. Both the counting pass and the writing pass run the same cache, reset to zeroes at
/// the start of every frame exactly as the decoders reset theirs, and since either code for a value
/// decodes to that same value the cache evolves identically whichever one is written; the writing pass
/// simply takes the shorter.
/// <para/>
/// <b>Marker choice.</b> A leaf whose value equals a marker becomes a cache slot, so a marker value can
/// never be sent directly. The markers are therefore picked among the values that need no direct leaf —
/// the smallest three, which is also what RAD's own files show. Where fewer than three such values exist
/// the cache is left out of the tree altogether and every marker names one unused value; a table that
/// would need every one of the 65,536 values as a direct leaf cannot be coded at all and is refused.
/// <para/>
/// <b>Sizes.</b> The header field for a table states the memory RAD's player sets aside for it, which in
/// every real file measured is four bytes for each node of the unpacked tree plus three more slots —
/// <c>(nodes + 3) * 4</c> — and this writes the same.
/// </remarks>
internal sealed class SmackerTableEncoder {

  /// <summary>The longest code the sixteen-bit tree gets. FFmpeg would accept 500; the deepest leaf in any
  /// real file measured is 23 bits, and 32 keeps the result within what any lookup-based player could be
  /// expected to take.</summary>
  private const int _LONGEST_CODE = 32;

  /// <summary>The longest code a byte sub-tree gets. FFmpeg refuses deeper than 27; the deepest in any real
  /// file measured is 14.</summary>
  private const int _LONGEST_BYTE_CODE = 16;

  private const int _MARKER_BASE = 0x10000;

  private readonly string _name;
  private readonly long[] _cachedCounts = new long[65536];
  private readonly long[] _plainCounts = new long[65536];
  private readonly long[] _markerCounts = new long[3];
  private readonly int[] _recent = new int[3];

  private SmackerHuffmanCode? _tree;
  private SmackerHuffmanCode? _low;
  private SmackerHuffmanCode? _high;
  private readonly int[] _markers = new int[3];
  private bool _usesCache;
  private bool _isAbsent;

  internal SmackerTableEncoder(string name) => this._name = name;

  /// <summary>Whether the file sends no tree for this table, which every decoder then reads as a constant
  /// zero costing no bits.</summary>
  internal bool IsAbsent => this._isAbsent;

  /// <summary>The header's size field for this table.</summary>
  internal uint AllocationSize => this._isAbsent || this._tree == null ? 16u : checked((uint)(this._tree.NodeCount + 3) * 4);

  /// <summary>Starts a frame: the cache holds three zeroes again.</summary>
  internal void BeginFrame() => Array.Clear(this._recent);

  /// <summary>Counts one value in the order it will be written.</summary>
  internal void Count(int value) {
    ++this._plainCounts[value];
    var slot = this._FindCached(value);
    if (slot >= 0)
      ++this._markerCounts[slot];
    else
      ++this._cachedCounts[value];

    this._Remember(value);
  }

  /// <summary>Builds the trees from everything counted.</summary>
  internal void Build() {
    var direct = new Dictionary<int, long>();
    for (var v = 0; v < 65536; ++v)
      if (this._cachedCounts[v] > 0)
        direct[v] = this._cachedCounts[v];

    // A table that only ever codes zero, or nothing at all, is cheaper sent as absent: every decoder reads
    // an absent table as a constant zero that costs no bits.
    var onlyZero = true;
    for (var v = 1; v < 65536 && onlyZero; ++v)
      onlyZero = this._plainCounts[v] == 0;
    if (onlyZero) {
      this._isAbsent = true;
      return;
    }

    var free = new List<int>(3);
    for (var v = 0; v < 65536 && free.Count < 3; ++v)
      if (!direct.ContainsKey(v))
        free.Add(v);

    this._usesCache = free.Count == 3;
    if (!this._usesCache) {
      direct.Clear();
      for (var v = 0; v < 65536; ++v)
        if (this._plainCounts[v] > 0)
          direct[v] = this._plainCounts[v];

      free.Clear();
      for (var v = 0; v < 65536 && free.Count < 1; ++v)
        if (!direct.ContainsKey(v))
          free.Add(v);

      if (free.Count == 0)
        throw new NotSupportedException(
          $"The Smacker {this._name} table would need a leaf for every one of the 65,536 sixteen-bit values. "
          + "A leaf equal to one of the table's three markers is read as a cache slot rather than as its "
          + "value, so at least one value must stay unused, and this film uses them all.");

      free.Add(free[0]);
      free.Add(free[0]);
    }

    free.CopyTo(this._markers);

    var leaves = new Dictionary<int, long>(direct);
    if (this._usesCache)
      for (var k = 0; k < 3; ++k)
        if (this._markerCounts[k] > 0)
          leaves[_MARKER_BASE + k] = this._markerCounts[k];

    this._tree = SmackerHuffmanCode.Build(leaves, _LONGEST_CODE);

    var lowCounts = new Dictionary<int, long>();
    var highCounts = new Dictionary<int, long>();
    foreach (var symbol in leaves.Keys) {
      var value = this._ValueOf(symbol);
      lowCounts[value & 0xFF] = lowCounts.GetValueOrDefault(value & 0xFF) + 1;
      highCounts[value >> 8] = highCounts.GetValueOrDefault(value >> 8) + 1;
    }

    this._low = _IsConstantZero(lowCounts) ? null : SmackerHuffmanCode.Build(lowCounts, _LONGEST_BYTE_CODE);
    this._high = _IsConstantZero(highCounts) ? null : SmackerHuffmanCode.Build(highCounts, _LONGEST_BYTE_CODE);
  }

  /// <summary>Writes the table as the tree section states it: the presence bit, and for a present table
  /// the two byte sub-trees, the three markers, the packed tree and its padding bit.</summary>
  internal void WriteTree(SmackerBitWriter writer) {
    if (this._isAbsent) {
      writer.WriteBit(0);
      return;
    }

    writer.WriteBit(1);
    _WriteByteTree(writer, this._low);
    _WriteByteTree(writer, this._high);
    foreach (var marker in this._markers)
      writer.WriteBits((uint)marker, 16);

    this._tree!.WriteShape(writer, symbol => {
      var value = this._ValueOf(symbol);
      this._low?.Write(writer, value & 0xFF);
      this._high?.Write(writer, value >> 8);
    });
    writer.WriteBit(0);
  }

  /// <summary>Writes one value, through whichever of its own leaf or a cache leaf holding it is
  /// shorter.</summary>
  internal void Write(SmackerBitWriter writer, int value) {
    if (this._isAbsent) {
      if (value != 0)
        throw new InvalidOperationException($"The Smacker {this._name} table was built absent but is asked for {value}.");
      return;
    }

    var tree = this._tree!;
    var best = tree.Contains(value) ? value : -1;
    var bestLength = best >= 0 ? tree.LengthOf(value) : int.MaxValue;
    if (this._usesCache)
      for (var k = 0; k < 3; ++k) {
        if (this._recent[k] != value)
          continue;
        var length = tree.LengthOf(_MARKER_BASE + k);
        if (length >= 0 && length < bestLength) {
          best = _MARKER_BASE + k;
          bestLength = length;
        }
      }

    if (best < 0)
      throw new InvalidOperationException(
        $"The Smacker {this._name} table has no code for {value} at this point; counting and writing disagree.");

    tree.Write(writer, best);
    this._Remember(value);
  }

  private int _ValueOf(int symbol) => symbol >= _MARKER_BASE ? this._markers[symbol - _MARKER_BASE] : symbol;

  private int _FindCached(int value) {
    for (var k = 0; k < 3; ++k)
      if (this._recent[k] == value)
        return k;
    return -1;
  }

  /// <summary>What every decoder does after a symbol: move it to the front unless it is there already.</summary>
  private void _Remember(int value) {
    if (value == this._recent[0])
      return;

    this._recent[2] = this._recent[1];
    this._recent[1] = this._recent[0];
    this._recent[0] = value;
  }

  private static bool _IsConstantZero(Dictionary<int, long> counts) => counts.Count == 1 && counts.ContainsKey(0);

  private static void _WriteByteTree(SmackerBitWriter writer, SmackerHuffmanCode? tree) {
    if (tree == null) {
      writer.WriteBit(0);
      return;
    }

    writer.WriteBit(1);
    tree.WriteShape(writer, symbol => writer.WriteBits((uint)symbol, 8));
    writer.WriteBit(0);
  }
}
