using System;
using System.Collections.Generic;

namespace FileFormat.Brunsli;

/// <summary>Writes the context map: which histogram each context uses, prefix coded as in Brotli.</summary>
/// <remarks>Converted from google/brunsli <c>context_map_encode.cc</c>, <c>huffman_encode.cc</c> and <c>huffman_tree.cc</c> (MIT).</remarks>
internal static class BrunsliContextMapEncoder {
  private const int _CODE_LENGTH_CODES = 18;
  private const int _MAX_ALPHABET = 272;

  private static readonly byte[] _StorageOrder = [1, 2, 3, 4, 0, 5, 17, 6, 16, 7, 8, 9, 10, 11, 12, 13, 14, 15];
  private static readonly byte[] _CodeLengthSymbols = [0, 7, 3, 2, 1, 15];
  private static readonly byte[] _CodeLengthBitLengths = [2, 4, 3, 2, 2, 4];

  public static void Write(int[] contextMap, int clusterCount, BrunsliBitWriter writer) {
    _WriteVarLenUint8(clusterCount - 1, writer);
    if (clusterCount == 1)
      return;

    var transformed = _MoveToFront(contextMap);
    var maxRunLengthPrefix = 6;
    var (symbols, extraBits) = _RunLengthCodeZeros(transformed, ref maxRunLengthPrefix);
    var histogram = new uint[_MAX_ALPHABET];
    foreach (var symbol in symbols)
      ++histogram[symbol];

    var useRle = maxRunLengthPrefix > 0;
    writer.Write(1, useRle ? 1 : 0);
    if (useRle)
      writer.Write(4, maxRunLengthPrefix - 1);

    var depths = new byte[_MAX_ALPHABET];
    var codes = new ushort[_MAX_ALPHABET];
    _BuildAndStoreHuffmanTree(histogram, clusterCount + maxRunLengthPrefix, depths, codes, writer);
    for (var i = 0; i < symbols.Count; ++i) {
      writer.Write(depths[symbols[i]], codes[symbols[i]]);
      if (symbols[i] > 0 && symbols[i] <= maxRunLengthPrefix)
        writer.Write(symbols[i], extraBits[i]);
    }

    // The map is always sent move-to-front transformed.
    writer.Write(1, 1);
  }

  private static void _WriteVarLenUint8(int value, BrunsliBitWriter writer) {
    if (value == 0) {
      writer.Write(1, 0);
      return;
    }

    writer.Write(1, 1);
    var bits = BrunsliContext.Log2Floor((uint)value);
    writer.Write(3, bits);
    writer.Write(bits, value - (1 << bits));
  }

  private static int[] _MoveToFront(int[] values) {
    if (values.Length == 0)
      return [];

    var max = 0;
    foreach (var v in values)
      max = Math.Max(max, v);

    var mtf = new List<int>(max + 1);
    for (var i = 0; i <= max; ++i)
      mtf.Add(i);

    var result = new int[values.Length];
    for (var i = 0; i < values.Length; ++i) {
      var index = mtf.IndexOf(values[i]);
      result[i] = index;
      mtf.RemoveAt(index);
      mtf.Insert(0, values[i]);
    }

    return result;
  }

  private static (List<int> Symbols, List<int> ExtraBits) _RunLengthCodeZeros(int[] input, ref int maxRunLengthPrefix) {
    var maxReps = 0;
    for (var i = 0; i < input.Length;) {
      while (i < input.Length && input[i] != 0)
        ++i;

      var start = i;
      while (i < input.Length && input[i] == 0)
        ++i;

      maxReps = Math.Max(maxReps, i - start);
    }

    var maxPrefix = maxReps > 0 ? BrunsliContext.Log2Floor((uint)maxReps) : 0;
    maxPrefix = Math.Min(maxPrefix, maxRunLengthPrefix);
    maxRunLengthPrefix = maxPrefix;
    var symbols = new List<int>();
    var extraBits = new List<int>();
    for (var i = 0; i < input.Length;) {
      if (input[i] != 0) {
        symbols.Add(input[i] + maxPrefix);
        extraBits.Add(0);
        ++i;
        continue;
      }

      var reps = 1;
      for (var k = i + 1; k < input.Length && input[k] == 0; ++k)
        ++reps;

      i += reps;
      while (reps != 0) {
        if (reps < 2 << maxPrefix) {
          var prefix = BrunsliContext.Log2Floor((uint)reps);
          symbols.Add(prefix);
          extraBits.Add(reps - (1 << prefix));
          break;
        }

        symbols.Add(maxPrefix);
        extraBits.Add((1 << maxPrefix) - 1);
        reps -= (2 << maxPrefix) - 1;
      }
    }

    return (symbols, extraBits);
  }

  private static void _BuildAndStoreHuffmanTree(uint[] histogram, int length, byte[] depth, ushort[] bits, BrunsliBitWriter writer) {
    var count = 0;
    Span<int> firstSymbols = stackalloc int[4];
    firstSymbols.Clear();
    for (var i = 0; i < length; ++i) {
      if (histogram[i] == 0)
        continue;

      if (count < 4)
        firstSymbols[count] = i;
      else if (count > 4)
        break;

      ++count;
    }

    var maxBits = 0;
    for (var counter = length - 1; counter != 0; counter >>= 1)
      ++maxBits;

    if (count <= 1) {
      writer.Write(4, 1);
      writer.Write(maxBits, firstSymbols[0]);
      return;
    }

    CreateHuffmanTree(histogram, length, 15, depth);
    _ConvertBitDepthsToSymbols(depth, length, bits);
    if (count <= 4)
      _StoreSimpleHuffmanTree(depth, firstSymbols[..count], maxBits, writer);
    else
      _StoreHuffmanTree(depth, length, writer);
  }

  private readonly record struct _Node(uint TotalCount, short Left, short RightOrValue);

  /// <summary>Huffman code lengths for <paramref name="data"/>, flattening counts until no code is longer than <paramref name="treeLimit"/>.</summary>
  internal static void CreateHuffmanTree(uint[] data, int length, int treeLimit, byte[] depth) {
    for (uint countLimit = 1;; countLimit *= 2) {
      var tree = new List<_Node>(2 * length + 1);
      for (var i = length; i != 0;) {
        --i;
        if (data[i] != 0)
          tree.Add(new(Math.Max(data[i], countLimit - 1), -1, (short)i));
      }

      var n = tree.Count;
      if (n == 1) {
        depth[tree[0].RightOrValue] = 1;
        break;
      }

      // List.Sort is unstable; an index tiebreak reproduces a stable sort.
      var ordered = new (_Node Node, int Index)[n];
      for (var i = 0; i < n; ++i)
        ordered[i] = (tree[i], i);

      Array.Sort(ordered, (a, b) => a.Node.TotalCount != b.Node.TotalCount ? a.Node.TotalCount.CompareTo(b.Node.TotalCount) : a.Index.CompareTo(b.Index));
      for (var i = 0; i < n; ++i)
        tree[i] = ordered[i].Node;

      var sentinel = new _Node(uint.MaxValue, -1, -1);
      tree.Add(sentinel);
      tree.Add(sentinel);
      var leaf = 0;
      var inner = n + 1;
      for (var k = n - 1; k != 0; --k) {
        int left, right;
        if (tree[leaf].TotalCount <= tree[inner].TotalCount)
          left = leaf++;
        else
          left = inner++;

        if (tree[leaf].TotalCount <= tree[inner].TotalCount)
          right = leaf++;
        else
          right = inner++;

        tree[^1] = new(tree[left].TotalCount + tree[right].TotalCount, (short)left, (short)right);
        tree.Add(sentinel);
      }

      _SetDepth(tree, 2 * n - 1, depth, 0);
      var max = 0;
      for (var i = 0; i < length; ++i)
        max = Math.Max(max, depth[i]);

      if (max <= treeLimit)
        break;
    }
  }

  private static void _SetDepth(List<_Node> pool, int at, byte[] depth, int level) {
    var node = pool[at];
    if (node.Left >= 0) {
      _SetDepth(pool, node.Left, depth, level + 1);
      _SetDepth(pool, node.RightOrValue, depth, level + 1);
    } else
      depth[node.RightOrValue] = (byte)level;
  }

  private static ushort _ReverseBits(int count, int bits) {
    ReadOnlySpan<byte> lut = [0x0, 0x8, 0x4, 0xC, 0x2, 0xA, 0x6, 0xE, 0x1, 0x9, 0x5, 0xD, 0x3, 0xB, 0x7, 0xF];
    var result = (int)lut[bits & 0xF];
    for (var i = 4; i < count; i += 4) {
      result <<= 4;
      bits >>= 4;
      result |= lut[bits & 0xF];
    }

    return (ushort)(result >> (-count & 3));
  }

  private static void _ConvertBitDepthsToSymbols(byte[] depth, int length, ushort[] bits) {
    Span<int> lengthCount = stackalloc int[16];
    lengthCount.Clear();
    for (var i = 0; i < length; ++i)
      ++lengthCount[depth[i]];

    lengthCount[0] = 0;
    Span<int> nextCode = stackalloc int[16];
    nextCode[0] = 0;
    var code = 0;
    for (var i = 1; i < 16; ++i) {
      code = (code + lengthCount[i - 1]) << 1;
      nextCode[i] = code;
    }

    for (var i = 0; i < length; ++i)
      if (depth[i] != 0)
        bits[i] = _ReverseBits(depth[i], nextCode[depth[i]]++ & 0xFFFF);
  }

  private static void _StoreSimpleHuffmanTree(byte[] depths, Span<int> symbols, int maxBits, BrunsliBitWriter writer) {
    writer.Write(2, 1);
    writer.Write(2, symbols.Length - 1);
    for (var i = 0; i < symbols.Length; ++i)
      for (var j = i + 1; j < symbols.Length; ++j)
        if (depths[symbols[j]] < depths[symbols[i]])
          (symbols[i], symbols[j]) = (symbols[j], symbols[i]);

    foreach (var symbol in symbols)
      writer.Write(maxBits, symbol);

    if (symbols.Length == 4)
      writer.Write(1, depths[symbols[0]] == 1 ? 1 : 0);
  }

  private static void _StoreHuffmanTree(byte[] depths, int length, BrunsliBitWriter writer) {
    var tree = new List<byte>(length);
    var extraBits = new List<byte>(length);
    _WriteHuffmanTree(depths, length, tree, extraBits);

    var histogram = new uint[_CODE_LENGTH_CODES];
    foreach (var symbol in tree)
      ++histogram[symbol];

    var codeCount = 0;
    var onlyCode = 0;
    for (var i = 0; i < _CODE_LENGTH_CODES; ++i) {
      if (histogram[i] == 0)
        continue;

      if (codeCount == 0) {
        onlyCode = i;
        codeCount = 1;
      } else {
        codeCount = 2;
        break;
      }
    }

    var codeLengthDepths = new byte[_CODE_LENGTH_CODES];
    var codeLengthBits = new ushort[_CODE_LENGTH_CODES];
    CreateHuffmanTree(histogram, _CODE_LENGTH_CODES, 5, codeLengthDepths);
    _ConvertBitDepthsToSymbols(codeLengthDepths, _CODE_LENGTH_CODES, codeLengthBits);

    var codesToStore = _CODE_LENGTH_CODES;
    if (codeCount > 1)
      for (; codesToStore > 0; --codesToStore)
        if (codeLengthDepths[_StorageOrder[codesToStore - 1]] != 0)
          break;

    var skip = 0;
    if (codeLengthDepths[_StorageOrder[0]] == 0 && codeLengthDepths[_StorageOrder[1]] == 0)
      skip = codeLengthDepths[_StorageOrder[2]] == 0 ? 3 : 2;

    writer.Write(2, skip);
    for (var i = skip; i < codesToStore; ++i) {
      var l = codeLengthDepths[_StorageOrder[i]];
      writer.Write(_CodeLengthBitLengths[l], _CodeLengthSymbols[l]);
    }

    // A code of a single symbol costs no bits per use.
    if (codeCount == 1)
      codeLengthDepths[onlyCode] = 0;

    for (var i = 0; i < tree.Count; ++i) {
      var symbol = tree[i];
      writer.Write(codeLengthDepths[symbol], codeLengthBits[symbol]);
      if (symbol == 16)
        writer.Write(2, extraBits[i]);
      else if (symbol == 17)
        writer.Write(3, extraBits[i]);
    }
  }

  private static void _WriteRepetitions(int previousValue, byte value, int repetitions, List<byte> tree, List<byte> extraBits) {
    if (previousValue != value) {
      tree.Add(value);
      extraBits.Add(0);
      --repetitions;
    }

    if (repetitions == 7) {
      tree.Add(value);
      extraBits.Add(0);
      --repetitions;
    }

    if (repetitions < 3) {
      for (var i = 0; i < repetitions; ++i) {
        tree.Add(value);
        extraBits.Add(0);
      }

      return;
    }

    repetitions -= 3;
    var start = tree.Count;
    while (true) {
      tree.Add(16);
      extraBits.Add((byte)(repetitions & 3));
      repetitions >>= 2;
      if (repetitions == 0)
        break;

      --repetitions;
    }

    tree.Reverse(start, tree.Count - start);
    extraBits.Reverse(start, extraBits.Count - start);
  }

  private static void _WriteZeroRepetitions(int repetitions, List<byte> tree, List<byte> extraBits) {
    if (repetitions == 11) {
      tree.Add(0);
      extraBits.Add(0);
      --repetitions;
    }

    if (repetitions < 3) {
      for (var i = 0; i < repetitions; ++i) {
        tree.Add(0);
        extraBits.Add(0);
      }

      return;
    }

    repetitions -= 3;
    var start = tree.Count;
    while (true) {
      tree.Add(17);
      extraBits.Add((byte)(repetitions & 7));
      repetitions >>= 3;
      if (repetitions == 0)
        break;

      --repetitions;
    }

    tree.Reverse(start, tree.Count - start);
    extraBits.Reverse(start, extraBits.Count - start);
  }

  private static void _WriteHuffmanTree(byte[] depth, int length, List<byte> tree, List<byte> extraBits) {
    var previousValue = 8;
    var newLength = length;
    for (var i = 0; i < length && depth[length - i - 1] == 0; ++i)
      --newLength;

    var rleForNonZero = false;
    var rleForZero = false;
    if (length > 50)
      _DecideOverRleUse(depth, newLength, out rleForNonZero, out rleForZero);

    for (var i = 0; i < newLength;) {
      var value = depth[i];
      var reps = 1;
      if ((value != 0 && rleForNonZero) || (value == 0 && rleForZero))
        for (var k = i + 1; k < newLength && depth[k] == value; ++k)
          ++reps;

      if (value == 0)
        _WriteZeroRepetitions(reps, tree, extraBits);
      else {
        _WriteRepetitions(previousValue, value, reps, tree, extraBits);
        previousValue = value;
      }

      i += reps;
    }
  }

  private static void _DecideOverRleUse(byte[] depth, int length, out bool rleForNonZero, out bool rleForZero) {
    var totalZero = 0;
    var totalNonZero = 0;
    var countZero = 1;
    var countNonZero = 1;
    for (var i = 0; i < length;) {
      var value = depth[i];
      var reps = 1;
      for (var k = i + 1; k < length && depth[k] == value; ++k)
        ++reps;

      if (reps >= 3 && value == 0) {
        totalZero += reps;
        ++countZero;
      }

      if (reps >= 4 && value != 0) {
        totalNonZero += reps;
        ++countNonZero;
      }

      i += reps;
    }

    rleForNonZero = totalNonZero > countNonZero * 2;
    rleForZero = totalZero > countZero * 2;
  }
}
