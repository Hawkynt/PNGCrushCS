// ACE Huffman trees, converted from acefile (https://github.com/droe/acefile, BSD-2-Clause,
// Copyright (c) 2017-2026 Daniel Roethlisberger and contributors). See THIRD-PARTY-NOTICE.acefile.txt.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Codecs.Archives;

/// <summary>
/// A canonical-ish ACE Huffman tree: a lookup table indexed by the next <see cref="MaxWidth"/> bits,
/// plus the code width of every symbol.
/// </summary>
internal sealed class AceHuffmanTree {
  private readonly int[] _codes;
  public int[] Widths { get; }
  public int MaxWidth { get; }

  public AceHuffmanTree(int[] codes, int[] widths, int maxWidth) {
    this._codes = codes;
    this.Widths = widths;
    this.MaxWidth = maxWidth;
  }

  public int ReadSymbol(AceBitStream bs) {
    var code = bs.PeekBits(this.MaxWidth);
    if (code >= this._codes.Length)
      throw new InvalidDataException("ACE Huffman code outside the tree.");
    var symbol = this._codes[code];
    bs.SkipBits(this.Widths[symbol]);
    return symbol;
  }
}

/// <summary>Reading and reconstructing ACE Huffman trees.</summary>
internal static class AceHuffman {
  private const int WidthWidthBits = 3;
  private const int MaxWidthWidth = (1 << WidthWidthBits) - 1;

  /// <summary>
  /// The descending in-place quicksort the reference implementation uses. Tree reconstruction depends
  /// on its exact (unstable) ordering among equal widths, so it is reproduced step for step.
  /// </summary>
  internal static void Quicksort(int[] keys, int[] values) {
    if (keys.Length > 0)
      Subrange(keys, values, 0, keys.Length - 1);

    static void Swap(int[] a, int i, int j) => (a[i], a[j]) = (a[j], a[i]);

    static void Subrange(int[] keys, int[] values, int left, int right) {
      var newLeft = left;
      var newRight = right;
      var m = keys[right];
      while (true) {
        while (keys[newLeft] > m)
          ++newLeft;
        while (keys[newRight] < m)
          --newRight;
        if (newLeft <= newRight) {
          Swap(keys, newLeft, newRight);
          Swap(values, newLeft, newRight);
          ++newLeft;
          --newRight;
        }
        if (newLeft >= newRight)
          break;
      }
      if (left < newRight) {
        if (left < newRight - 1)
          Subrange(keys, values, left, newRight);
        else if (keys[left] < keys[newRight]) {
          Swap(keys, left, newRight);
          Swap(values, left, newRight);
        }
      }
      if (right > newLeft) {
        if (newLeft < right - 1)
          Subrange(keys, values, newLeft, right);
        else if (keys[newLeft] < keys[right]) {
          Swap(keys, newLeft, right);
          Swap(values, newLeft, right);
        }
      }
    }
  }

  /// <summary>
  /// Orders the used symbols as the decoder does: descending width under <see cref="Quicksort"/>, then
  /// reversed, so the shortest codes come first. A single used symbol is promoted to width 1.
  /// </summary>
  private static (int[] Symbols, int[] Widths) Order(int[] widths) {
    var symbols = new int[widths.Length];
    for (var i = 0; i < symbols.Length; ++i)
      symbols[i] = i;
    var sorted = (int[])widths.Clone();
    Quicksort(sorted, symbols);
    var used = 0;
    while (used < sorted.Length && sorted[used] != 0)
      ++used;
    if (used < 2) {
      // The decoder skips 1 bit for the lone symbol but fills the table from its original width.
      widths[symbols[0]] = 1;
      if (used == 0)
        ++used;
    }
    var orderedSymbols = symbols[..used];
    var orderedWidths = sorted[..used];
    Array.Reverse(orderedSymbols);
    Array.Reverse(orderedWidths);
    return (orderedSymbols, orderedWidths);
  }

  public static AceHuffmanTree MakeTree(int[] widths, int maxWidth) {
    var (symbols, sortedWidths) = Order(widths);
    var maxCodes = 1 << maxWidth;
    var codes = new List<int>(maxCodes);
    for (var i = 0; i < symbols.Length; ++i) {
      var w = sortedWidths[i];
      if (w > maxWidth)
        throw new InvalidDataException("ACE Huffman width exceeds the maximum.");
      var repeat = 1 << (maxWidth - w);
      for (var r = 0; r < repeat; ++r)
        codes.Add(symbols[i]);
      if (codes.Count > maxCodes)
        throw new InvalidDataException("ACE Huffman tree overfull.");
    }
    return new AceHuffmanTree([.. codes], widths, maxWidth);
  }

  public static AceHuffmanTree ReadTree(AceBitStream bs, int maxWidth, int numCodes) {
    var numWidths = (int)bs.ReadBits(9) + 1;
    if (numWidths > numCodes + 1)
      numWidths = numCodes + 1;
    var lowerWidth = (int)bs.ReadBits(4);
    var upperWidth = (int)bs.ReadBits(4);

    var widthWidths = new int[upperWidth + 1];
    for (var i = 0; i < widthWidths.Length; ++i)
      widthWidths[i] = (int)bs.ReadBits(WidthWidthBits);
    var widthTree = MakeTree(widthWidths, MaxWidthWidth);

    var widths = new List<int>(numWidths);
    while (widths.Count < numWidths) {
      var symbol = widthTree.ReadSymbol(bs);
      if (symbol < upperWidth)
        widths.Add(symbol);
      else {
        var length = Math.Min((int)bs.ReadBits(4) + 4, numWidths - widths.Count);
        for (var i = 0; i < length; ++i)
          widths.Add(0);
      }
    }
    if (upperWidth > 0)
      for (var i = 1; i < widths.Count; ++i)
        widths[i] = (widths[i] + widths[i - 1]) % upperWidth;
    for (var i = 0; i < widths.Count; ++i)
      if (widths[i] > 0)
        widths[i] += lowerWidth;
    return MakeTree([.. widths], maxWidth);
  }
}
