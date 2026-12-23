using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>A prefix code: decodes symbols from a bitstream and states each symbol's code for writing.</summary>
/// <remarks>
/// RealVideo 3 and 4 state their codes in two ways, and both are built here the way FFmpeg builds them
/// (<c>rv34_gen_vlc_ext</c> in <c>rv34.c</c>, <c>ff_vlc_init_from_lengths</c> in <c>vlc.c</c>):
/// <list type="bullet">
/// <item>by a length per symbol index, assigned canonically — shorter codes first, and within one length
/// in index order; a length of zero means the index has no code;</item>
/// <item>by a list of (symbol, length) pairs whose codes follow one another in list order.</item>
/// </list>
/// Decoding goes through a first-level table indexed by the next few bits, with second-level tables for
/// the codes longer than that, which keeps every symbol at one or two lookups.
/// </remarks>
internal sealed class Rv34Vlc {

  private const int _PRIMARY_BITS = 9;

  /// <summary>Per symbol value: its code, or -1 when it has none.</summary>
  private readonly Dictionary<int, (int Code, int Length)> _codes = [];

  /// <summary>Lookup entries: a symbol with its length, or a pointer into a second-level table.</summary>
  private readonly int[] _table;
  private readonly int _primaryBits;

  // An entry packs (value << 8) | (length or 0x80 | subtable bits). Value -1 with length 0 is "no code".
  private const int _SUBTABLE_FLAG = 0x80;

  private Rv34Vlc(List<(int Symbol, int Code, int Length)> entries) {
    var maxLength = 0;
    foreach (var (symbol, code, length) in entries) {
      maxLength = Math.Max(maxLength, length);
      this._codes.TryAdd(symbol, (code, length));
    }

    this._primaryBits = Math.Min(maxLength, _PRIMARY_BITS);
    var table = new List<int>(new int[1 << this._primaryBits]);
    for (var i = 0; i < table.Count; ++i)
      table[i] = _Empty;

    // Codes that fit the first level fill every entry they prefix.
    var longCodes = new Dictionary<int, List<(int Symbol, int Code, int Length)>>();
    foreach (var entry in entries) {
      if (entry.Length <= this._primaryBits) {
        var shift = this._primaryBits - entry.Length;
        var first = entry.Code << shift;
        for (var i = 0; i < 1 << shift; ++i)
          table[first + i] = (entry.Symbol << 8) | entry.Length;
      } else {
        var prefix = entry.Code >> (entry.Length - this._primaryBits);
        if (!longCodes.TryGetValue(prefix, out var group))
          longCodes[prefix] = group = [];
        group.Add(entry);
      }
    }

    foreach (var (prefix, group) in longCodes) {
      var groupMax = 0;
      foreach (var entry in group)
        groupMax = Math.Max(groupMax, entry.Length);
      var subBits = groupMax - this._primaryBits;
      var start = table.Count;
      for (var i = 0; i < 1 << subBits; ++i)
        table.Add(_Empty);

      foreach (var entry in group) {
        var rest = entry.Length - this._primaryBits;
        var low = entry.Code & ((1 << rest) - 1);
        var shift = subBits - rest;
        for (var i = 0; i < 1 << shift; ++i)
          table[start + (low << shift) + i] = (entry.Symbol << 8) | rest;
      }

      table[prefix] = (start << 8) | _SUBTABLE_FLAG | subBits;
    }

    this._table = [.. table];
  }

  private static int _Empty => -1 << 8;

  /// <summary>Builds the canonical code FFmpeg's <c>rv34_gen_vlc_ext</c> assigns from per-index lengths.</summary>
  /// <param name="lengths">The length of each index's code; zero for an index without one.</param>
  /// <param name="symbolOf">Maps an index to the symbol it decodes to.</param>
  internal static Rv34Vlc FromLengths(ReadOnlySpan<byte> lengths, Func<int, int> symbolOf) {
    Span<int> counts = stackalloc int[17];
    Span<int> next = stackalloc int[18];
    foreach (var length in lengths)
      ++counts[length];

    counts[0] = 0;
    next[0] = 0;
    for (var i = 0; i < 16; ++i)
      next[i + 1] = (next[i] + counts[i]) << 1;

    var entries = new List<(int, int, int)>(lengths.Length);
    for (var i = 0; i < lengths.Length; ++i) {
      int length = lengths[i];
      var code = next[length]++;
      if (length != 0)
        entries.Add((symbolOf(i), code, length));
    }

    return new(entries);
  }

  /// <summary>Builds the code FFmpeg's <c>ff_vlc_init_from_lengths</c> assigns to (symbol, length) pairs in order.</summary>
  /// <param name="symbols">Each code's symbol.</param>
  /// <param name="lengths">Each code's length, in the same order; codes are consecutive in this order.</param>
  internal static Rv34Vlc FromOrderedLengths(ReadOnlySpan<int> symbols, ReadOnlySpan<byte> lengths) {
    var entries = new List<(int, int, int)>(lengths.Length);
    ulong code = 0;
    for (var i = 0; i < lengths.Length; ++i) {
      int length = lengths[i];
      if (length == 0)
        continue;

      entries.Add((symbols[i], (int)(code >> (32 - length)), length));
      code += 1UL << (32 - length);
    }

    return new(entries);
  }

  /// <summary>Builds a (symbol, length) table stored as interleaved pairs, as RealVideo 4's tables are.</summary>
  internal static Rv34Vlc FromPairs(ReadOnlySpan<byte> pairs) {
    var count = pairs.Length / 2;
    var symbols = new int[count];
    var lengths = new byte[count];
    for (var i = 0; i < count; ++i) {
      symbols[i] = pairs[2 * i];
      lengths[i] = pairs[2 * i + 1];
    }

    return FromOrderedLengths(symbols, lengths);
  }

  /// <summary>Decodes one symbol.</summary>
  /// <returns>The symbol, or -1 when the bits are no code of this table.</returns>
  internal int Decode(ref Rv34BitReader reader) {
    var entry = this._table[reader.Peek(this._primaryBits)];
    if ((entry & _SUBTABLE_FLAG) == 0) {
      var length = entry & 0x7F;
      if (length == 0)
        return -1;

      reader.Skip(length);
      return entry >> 8;
    }

    reader.Skip(this._primaryBits);
    var subBits = entry & 0x7F;
    var sub = this._table[(entry >> 8) + reader.Peek(subBits)];
    var rest = sub & 0x7F;
    if (rest == 0)
      return -1;

    reader.Skip(rest);
    return sub >> 8;
  }

  /// <summary>The code and length of <paramref name="symbol"/>, for writing.</summary>
  /// <returns>False when the table has no code for it.</returns>
  internal bool TryGetCode(int symbol, out int code, out int length) {
    if (this._codes.TryGetValue(symbol, out var found)) {
      (code, length) = found;
      return true;
    }

    code = length = 0;
    return false;
  }
}
