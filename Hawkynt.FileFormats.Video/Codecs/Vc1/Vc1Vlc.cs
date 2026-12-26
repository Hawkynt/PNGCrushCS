using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// A variable-length code read by multi-level table lookup, built from code words, their lengths and
/// optionally the symbols they stand for.
/// </summary>
/// <remarks>
/// This is the shape FFmpeg builds its VC-1 tables in: without explicit symbols a code's symbol is its
/// position in the list. A bit pattern no code starts is read as symbol -1 and consumes nothing, which is
/// what FFmpeg's reader does for the incomplete tables (the norm-6 and some AC tables are not prefix-complete)
/// and what the callers that test for a negative index rely on.
/// </remarks>
internal sealed class Vc1Vlc {

  private const int _LEVEL_BITS = 9;

  // Each table entry packs (symbol << 8) | length for a leaf, and ~(subtable << 8 | bits) for a link.
  private readonly int[][] _tables;
  private readonly int _rootBits;

  /// <summary>The longest code, in bits.</summary>
  internal int MaxLength { get; }

  /// <param name="lengths">The length of each code in bits; a zero length leaves the entry out.</param>
  /// <param name="codes">The code words, right-aligned.</param>
  /// <param name="symbols">The symbol of each code, or <see langword="null"/> to use its position.</param>
  internal Vc1Vlc(ReadOnlySpan<byte> lengths, ReadOnlySpan<uint> codes, ReadOnlySpan<int> symbols = default) {
    if (lengths.Length != codes.Length || (!symbols.IsEmpty && symbols.Length != codes.Length))
      throw new ArgumentException("A VLC table needs one length, one code and at most one symbol per entry.");

    var entries = new List<(uint Code, int Length, int Symbol)>(lengths.Length);
    var maxLength = 0;
    for (var i = 0; i < lengths.Length; ++i) {
      var length = lengths[i];
      if (length == 0)
        continue;
      if (length > 32 || (length < 32 && codes[i] >> length != 0))
        throw new ArgumentException($"VLC entry {i} states code {codes[i]} in {length} bits, which does not fit.");
      entries.Add((codes[i], length, symbols.IsEmpty ? i : symbols[i]));
      maxLength = Math.Max(maxLength, length);
    }

    this.MaxLength = maxLength;
    this._rootBits = Math.Min(Math.Max(maxLength, 1), _LEVEL_BITS);
    var tables = new List<int[]>();
    _Build(tables, entries, 0, this._rootBits);
    this._tables = [.. tables];
  }

  /// <summary>Builds a table from interleaved code and length pairs, the layout <see cref="Vc1VlcTable"/> uses.</summary>
  internal static Vc1Vlc FromPairs(ReadOnlySpan<int> pairs) {
    var lengths = new byte[pairs.Length / 2];
    var codes = new uint[pairs.Length / 2];
    for (var i = 0; i < lengths.Length; ++i) {
      codes[i] = (uint)pairs[2 * i];
      lengths[i] = (byte)pairs[(2 * i) + 1];
    }
    return new(lengths, codes);
  }

  private static int _Build(List<int[]> tables, List<(uint Code, int Length, int Symbol)> entries, int prefixLength, int bits) {
    var table = new int[1 << bits];
    var index = tables.Count;
    tables.Add(table);

    // Leaves first: every code ending within this level fills its range of cells.
    var longer = new Dictionary<int, List<(uint Code, int Length, int Symbol)>>();
    foreach (var entry in entries) {
      var remaining = entry.Length - prefixLength;
      var code = entry.Length == 32 && prefixLength == 0 ? entry.Code : entry.Code & (uint)((1L << remaining) - 1);
      if (remaining <= bits) {
        var from = (int)(code << (bits - remaining));
        var span = 1 << (bits - remaining);
        for (var i = from; i < from + span; ++i) {
          if (table[i] != 0)
            throw new InvalidOperationException("Two VLC codes share a prefix, so the table is not a prefix code.");
          table[i] = (entry.Symbol << 8) | remaining;
        }
      } else {
        var cell = (int)(code >> (remaining - bits));
        if (!longer.TryGetValue(cell, out var list))
          longer[cell] = list = [];
        list.Add(entry);
      }
    }

    foreach (var (cell, list) in longer) {
      if (table[cell] != 0)
        throw new InvalidOperationException("Two VLC codes share a prefix, so the table is not a prefix code.");
      var deepest = 0;
      foreach (var entry in list)
        deepest = Math.Max(deepest, entry.Length - prefixLength - bits);
      var subBits = Math.Min(deepest, _LEVEL_BITS);
      var sub = _Build(tables, list, prefixLength + bits, subBits);
      table[cell] = ~((sub << 8) | subBits);
    }

    return index;
  }

  /// <summary>Reads one code; returns its symbol, or -1 (consuming nothing further) for an unknown code.</summary>
  internal int Read(Vc1GetBits reader) {
    var table = this._tables[0];
    var bits = this._rootBits;
    for (;;) {
      var entry = table[reader.ShowBits(bits)];
      if (entry > 0) {
        reader.SkipBits(entry & 0xFF);
        return entry >> 8;
      }
      if (entry == 0) {
        // FFmpeg's reader leaves the position where the unknown code began within the current level.
        return -1;
      }
      var link = ~entry;
      reader.SkipBits(bits);
      table = this._tables[link >> 8];
      bits = link & 0xFF;
    }
  }
}
