using System;
using System.IO;

namespace FileFormat.Basis;

/// <summary>
/// The canonical Huffman decoding table of the ETC1S ("BasisLZ") streams: a 10-bit fast lookup plus
/// an overflow tree for longer codes. Converted from basis_universal's
/// <c>basist::huffman_decoding_table</c> (transcoder/basisu_transcoder_internal.h).
/// </summary>
/// <remarks>
/// The tables are Deflate-style canonical codes with far more symbols (up to 2^14), and the codes
/// are stored bit-reversed so the decoder can index with the low bits of an LSB-first bit buffer.
/// The construction below mirrors upstream step by step, including its Kraft check (the sum is taken
/// over code sizes 1..30 and must fill 2^31) and its acceptance of a lone symbol, because a table
/// basisu accepts and this one refused — or the reverse — is a file one side cannot read.
/// </remarks>
internal sealed class BasisEtc1sHuffmanTable {

  /// <summary>basisu's <c>cHuffmanMaxSupportedInternalCodeSize</c>.</summary>
  internal const int MaxSupportedInternalCodeSize = 31;

  /// <summary>basisu's <c>cHuffmanMaxSupportedCodeSize</c>, the largest code size a stored table can carry.</summary>
  internal const int MaxSupportedCodeSize = 16;

  /// <summary>basisu's <c>cHuffmanFastLookupBits</c>.</summary>
  internal const int FastLookupBits = 10;

  /// <summary>basisu's <c>cHuffmanMaxSymsLog2</c>: the stored symbol count is a 14-bit field.</summary>
  internal const int MaxSymsLog2 = 14;

  /// <summary>basisu's <c>cHuffmanMaxSyms</c>.</summary>
  internal const int MaxSyms = 1 << MaxSymsLog2;

  /// <summary>basisu's <c>cHuffmanTotalCodelengthCodes</c> and the four run codes that follow 0..16.</summary>
  internal const int TotalCodelengthCodes = 21;
  internal const int SmallZeroRunCode = 17;
  internal const int BigZeroRunCode = 18;
  internal const int SmallRepeatCode = 19;
  internal const int BigRepeatCode = 20;

  internal const int SmallZeroRunSizeMin = 3;
  internal const int SmallZeroRunSizeMax = 10;
  internal const int SmallZeroRunExtraBits = 3;
  internal const int BigZeroRunSizeMin = 11;
  internal const int BigZeroRunSizeMax = 138;
  internal const int BigZeroRunExtraBits = 7;
  internal const int SmallRepeatSizeMin = 3;
  internal const int SmallRepeatSizeMax = 6;
  internal const int SmallRepeatExtraBits = 2;
  internal const int BigRepeatSizeMin = 7;
  internal const int BigRepeatSizeMax = 134;
  internal const int BigRepeatExtraBits = 7;

  /// <summary>
  /// basisu's <c>g_huffman_sorted_codelength_codes</c>: the order the code-length code sizes are
  /// stored in, so a table can stop early once the remaining ones are all zero.
  /// </summary>
  internal static ReadOnlySpan<byte> SortedCodelengthCodes => [
    SmallZeroRunCode, BigZeroRunCode, SmallRepeatCode, BigRepeatCode, 0, 8, 7, 9, 6, 0xA, 5, 0xB, 4, 0xC, 3, 0xD, 2, 0xE, 1, 0xF, 0x10
  ];

  private readonly byte[] _codeSizes;
  private readonly int[] _lookup;
  private readonly short[] _tree;

  private BasisEtc1sHuffmanTable(byte[] codeSizes, int[] lookup, short[] tree) {
    this._codeSizes = codeSizes;
    this._lookup = lookup;
    this._tree = tree;
  }

  /// <summary>An empty table, what a stored symbol count of zero produces.</summary>
  internal static BasisEtc1sHuffmanTable Empty { get; } = new([], [], []);

  /// <summary>The number of symbols the table was built for (upstream's <c>get_code_sizes().size()</c>).</summary>
  internal int SymbolCount => this._codeSizes.Length;

  /// <summary>Whether the table can decode anything — upstream's <c>is_valid()</c>.</summary>
  internal bool IsValid => this._codeSizes.Length > 0;

  internal int[] Lookup => this._lookup;

  internal short[] Tree => this._tree;

  /// <summary>
  /// Builds the table from per-symbol code sizes — converted from <c>huffman_decoding_table::init</c>.
  /// </summary>
  /// <exception cref="InvalidDataException">The sizes do not form a usable prefix code.</exception>
  internal static BasisEtc1sHuffmanTable Create(ReadOnlySpan<byte> codeSizes) {
    var totalSyms = codeSizes.Length;
    if (totalSyms == 0)
      return Empty;

    const int fastLookupSize = 1 << FastLookupBits;
    var lookup = new int[fastLookupSize];
    var tree = new short[totalSyms * 2];

    Span<uint> symsUsingCodeSize = stackalloc uint[MaxSupportedInternalCodeSize + 1];
    symsUsingCodeSize.Clear();
    for (var i = 0; i < totalSyms; ++i) {
      if (codeSizes[i] > MaxSupportedInternalCodeSize)
        throw new InvalidDataException("Basis ETC1S Huffman table has a code size beyond the supported maximum.");
      ++symsUsingCodeSize[codeSizes[i]];
    }

    Span<uint> nextCode = stackalloc uint[MaxSupportedInternalCodeSize + 1];
    nextCode.Clear();

    uint usedSyms = 0, total = 0;
    for (var i = 1; i < MaxSupportedInternalCodeSize; ++i) {
      usedSyms += symsUsingCodeSize[i];
      nextCode[i + 1] = total = unchecked((total + symsUsingCodeSize[i]) << 1);
    }

    if ((1U << MaxSupportedInternalCodeSize) != total && usedSyms != 1U)
      throw new InvalidDataException("Basis ETC1S Huffman table code sizes do not form a complete prefix code.");

    // A lone symbol is accepted by upstream whatever its size. basisu's encoder always gives it size 1, and
    // with any other size the unfilled half of the code space would decode as a silent symbol 0, so refuse it.
    if (usedSyms == 1U)
      for (var i = 0; i < totalSyms; ++i)
        if (codeSizes[i] > 1)
          throw new InvalidDataException("Basis ETC1S Huffman table has a single symbol with a code longer than one bit.");

    for (int treeNext = -1, symIndex = 0; symIndex < totalSyms; ++symIndex) {
      uint revCode = 0;
      int codeSize = codeSizes[symIndex];
      if (codeSize == 0)
        continue;

      var curCode = nextCode[codeSize]++;
      for (var l = codeSize; l > 0; --l, curCode >>= 1)
        revCode = (revCode << 1) | (curCode & 1);

      if (codeSize <= FastLookupBits) {
        var k = (codeSize << 16) | symIndex;
        while (revCode < fastLookupSize) {
          if (lookup[revCode] != 0)
            throw new InvalidDataException("Basis ETC1S Huffman table code sizes cannot form a valid prefix code.");

          lookup[revCode] = k;
          revCode += 1U << codeSize;
        }

        continue;
      }

      int treeCur;
      var lookupIndex = (int)(revCode & (fastLookupSize - 1));
      if ((treeCur = lookup[lookupIndex]) == 0) {
        lookup[lookupIndex] = treeNext;
        treeCur = treeNext;
        treeNext -= 2;
      }

      if (treeCur >= 0)
        throw new InvalidDataException("Basis ETC1S Huffman table code sizes cannot form a valid prefix code.");

      revCode >>= FastLookupBits - 1;

      int idx;
      for (var j = codeSize; j > FastLookupBits + 1; --j) {
        treeCur -= (int)((revCode >>= 1) & 1);

        idx = -treeCur - 1;
        if (idx < 0)
          throw new InvalidDataException("Basis ETC1S Huffman table tree is malformed.");
        if (idx >= tree.Length)
          Array.Resize(ref tree, idx + 1);

        if (tree[idx] == 0) {
          tree[idx] = (short)treeNext;
          treeCur = treeNext;
          treeNext -= 2;
        } else {
          treeCur = tree[idx];
          if (treeCur >= 0)
            throw new InvalidDataException("Basis ETC1S Huffman table code sizes cannot form a valid prefix code.");
        }
      }

      treeCur -= (int)((revCode >>= 1) & 1);

      idx = -treeCur - 1;
      if (idx < 0)
        throw new InvalidDataException("Basis ETC1S Huffman table tree is malformed.");
      if (idx >= tree.Length)
        Array.Resize(ref tree, idx + 1);

      if (tree[idx] != 0)
        throw new InvalidDataException("Basis ETC1S Huffman table code sizes cannot form a valid prefix code.");

      tree[idx] = (short)symIndex;
    }

    return new(codeSizes.ToArray(), lookup, tree);
  }
}
