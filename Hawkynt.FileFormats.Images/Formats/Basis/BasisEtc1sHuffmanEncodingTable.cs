using System;

namespace FileFormat.Basis;

/// <summary>
/// Builds length-limited canonical Huffman codes from symbol frequencies — converted from basis_universal's
/// <c>basisu::huffman_encoding_table</c> together with <c>canonical_huffman_radix_sort_syms</c>,
/// <c>canonical_huffman_calculate_minimum_redundancy</c> and <c>canonical_huffman_enforce_max_code_size</c>
/// (encoder/basisu_enc.cpp).
/// </summary>
/// <remarks>
/// The code sizes come from Moffat and Katajainen's in-place minimum-redundancy algorithm over the
/// frequency-sorted symbols, then the Deflate-style length limiting; the codes are assigned
/// canonically and stored bit-reversed for the LSB-first <see cref="BasisEtc1sBitWriter"/>. A lone used
/// symbol gets a one-bit code, which is what <see cref="BasisEtc1sHuffmanTable"/> expects.
/// </remarks>
internal sealed class BasisEtc1sHuffmanEncodingTable {

  private BasisEtc1sHuffmanEncodingTable(ushort[] codes, byte[] codeSizes) {
    this.Codes = codes;
    this.CodeSizes = codeSizes;
  }

  /// <summary>The bit-reversed code of each symbol.</summary>
  public ushort[] Codes { get; }

  /// <summary>The code size of each symbol, 0 for unused symbols.</summary>
  public byte[] CodeSizes { get; }

  /// <summary>One past the last symbol with a code — upstream's <c>get_total_used_codes</c>.</summary>
  public int TotalUsedCodes {
    get {
      for (var i = this.CodeSizes.Length - 1; i >= 0; --i)
        if (this.CodeSizes[i] != 0)
          return i + 1;
      return 0;
    }
  }

  /// <summary>
  /// Builds the table from 32-bit frequencies, scaling them to 16 bits first when needed — upstream's
  /// <c>init(num_syms, const uint32_t*, max_code_size)</c>.
  /// </summary>
  /// <exception cref="ArgumentException">No symbol is used, there are too many symbols, or the size limit is unsupported.</exception>
  public static BasisEtc1sHuffmanEncodingTable Create(ReadOnlySpan<uint> frequencies, int maxCodeSize) {
    var numSyms = frequencies.Length;
    if (numSyms == 0 || numSyms > BasisEtc1sHuffmanTable.MaxSyms)
      throw new ArgumentException("Huffman alphabet size is out of range.", nameof(frequencies));

    var symFreq = new ushort[numSyms];
    uint maxFreq = 0;
    foreach (var f in frequencies)
      maxFreq = Math.Max(maxFreq, f);

    if (maxFreq < ushort.MaxValue) {
      for (var i = 0; i < numSyms; ++i)
        symFreq[i] = (ushort)frequencies[i];
    } else {
      for (var i = 0; i < numSyms; ++i)
        if (frequencies[i] != 0) {
          var f = (uint)(((ulong)frequencies[i] * 65534U + (maxFreq >> 1)) / maxFreq);
          symFreq[i] = (ushort)Math.Clamp(f, 1U, 65534U);
        }
    }

    return _Create(symFreq, maxCodeSize);
  }

  private struct SymFreq {
    public uint Key;
    public ushort SymIndex;
  }

  // init(num_syms, const uint16_t*, max_code_size)
  private static BasisEtc1sHuffmanEncodingTable _Create(ushort[] freq, int maxCodeSize) {
    if (maxCodeSize > BasisEtc1sHuffmanTable.MaxSupportedCodeSize)
      throw new ArgumentOutOfRangeException(nameof(maxCodeSize));

    var numSyms = freq.Length;
    var totalUsedSyms = 0;
    foreach (var f in freq)
      if (f != 0)
        ++totalUsedSyms;

    if (totalUsedSyms == 0)
      throw new ArgumentException("Huffman table needs at least one used symbol.", nameof(freq));

    var symFreq0 = new SymFreq[totalUsedSyms];
    var symFreq1 = new SymFreq[totalUsedSyms];
    for (int i = 0, j = 0; i < numSyms; ++i)
      if (freq[i] != 0)
        symFreq0[j++] = new() { Key = freq[i], SymIndex = (ushort)i };

    var sorted = _RadixSortSyms(totalUsedSyms, symFreq0, symFreq1);
    _CalculateMinimumRedundancy(sorted, totalUsedSyms);

    Span<int> numCodes = stackalloc int[BasisEtc1sHuffmanTable.MaxSupportedInternalCodeSize + 1];
    numCodes.Clear();
    for (var i = 0; i < totalUsedSyms; ++i) {
      if (sorted[i].Key > BasisEtc1sHuffmanTable.MaxSupportedInternalCodeSize)
        throw new InvalidOperationException("Huffman code size exceeds the internal maximum.");
      ++numCodes[(int)sorted[i].Key];
    }

    _EnforceMaxCodeSize(numCodes, totalUsedSyms, maxCodeSize);

    var codeSizes = new byte[numSyms];
    var codes = new ushort[numSyms];

    for (int i = 1, j = totalUsedSyms; i <= maxCodeSize; ++i)
      for (var l = numCodes[i]; l > 0; --l)
        codeSizes[sorted[--j].SymIndex] = (byte)i;

    Span<uint> nextCode = stackalloc uint[BasisEtc1sHuffmanTable.MaxSupportedInternalCodeSize + 1];
    nextCode.Clear();
    nextCode[1] = 0;
    for (uint j = 0, i = 2; i <= maxCodeSize; ++i)
      nextCode[(int)i] = j = (j + (uint)numCodes[(int)i - 1]) << 1;

    for (var i = 0; i < numSyms; ++i) {
      int codeSize = codeSizes[i];
      if (codeSize == 0)
        continue;

      uint revCode = 0;
      var code = nextCode[codeSize]++;
      for (var l = codeSize; l > 0; --l, code >>= 1)
        revCode = (revCode << 1) | (code & 1);
      codes[i] = (ushort)revCode;
    }

    return new(codes, codeSizes);
  }

  // canonical_huffman_radix_sort_syms: a stable two-pass LSD radix sort on the 16-bit frequencies.
  private static SymFreq[] _RadixSortSyms(int numSyms, SymFreq[] syms0, SymFreq[] syms1) {
    var totalPasses = 2;
    var hist = new uint[256 * 2];
    var cur = syms0;
    var next = syms1;

    for (var i = 0; i < numSyms; ++i) {
      var freq = syms0[i].Key;
      ++hist[freq & 0xFF];
      ++hist[256 + ((freq >> 8) & 0xFF)];
    }

    while (totalPasses > 1 && numSyms == hist[(totalPasses - 1) * 256])
      --totalPasses;

    Span<uint> offsets = stackalloc uint[256];
    for (int passShift = 0, pass = 0; pass < totalPasses; ++pass, passShift += 8) {
      var histBase = pass << 8;
      uint curOfs = 0;
      for (var i = 0; i < 256; ++i) {
        offsets[i] = curOfs;
        curOfs += hist[histBase + i];
      }

      for (var i = 0; i < numSyms; ++i)
        next[offsets[(int)((cur[i].Key >> passShift) & 0xFF)]++] = cur[i];

      (cur, next) = (next, cur);
    }

    return cur;
  }

  // canonical_huffman_calculate_minimum_redundancy: "In-Place Calculation of Minimum Redundancy Codes" (Moffat, Katajainen).
  private static void _CalculateMinimumRedundancy(SymFreq[] a, int numSyms) {
    if (numSyms == 0)
      return;

    if (numSyms == 1) {
      a[0].Key = 1;
      return;
    }

    a[0].Key += a[1].Key;

    int s = 2, r = 0, next;
    for (next = 1; next < numSyms - 1; ++next) {
      if (s >= numSyms || a[r].Key < a[s].Key) {
        a[next].Key = a[r].Key;
        a[r].Key = (uint)next;
        ++r;
      } else {
        a[next].Key = a[s].Key;
        ++s;
      }

      if (s >= numSyms || (r < next && a[r].Key < a[s].Key)) {
        a[next].Key += a[r].Key;
        a[r].Key = (uint)next;
        ++r;
      } else {
        a[next].Key += a[s].Key;
        ++s;
      }
    }

    a[numSyms - 2].Key = 0;

    for (next = numSyms - 3; next >= 0; --next)
      a[next].Key = 1 + a[(int)a[next].Key].Key;

    int numAvail = 1, numUsed = 0, depth = 0;
    r = numSyms - 2;
    next = numSyms - 1;
    while (numAvail > 0) {
      for (; r >= 0 && (int)a[r].Key == depth; ++numUsed, --r) {
      }

      for (; numAvail > numUsed; --next, --numAvail)
        a[next].Key = (uint)depth;

      numAvail = 2 * numUsed;
      numUsed = 0;
      ++depth;
    }
  }

  // canonical_huffman_enforce_max_code_size: the Deflate-style rebalancing of over-long codes.
  private static void _EnforceMaxCodeSize(Span<int> numCodes, int codeListLen, int maxCodeSize) {
    if (codeListLen <= 1)
      return;

    for (var i = maxCodeSize + 1; i <= BasisEtc1sHuffmanTable.MaxSupportedInternalCodeSize; ++i)
      numCodes[maxCodeSize] += numCodes[i];

    uint total = 0;
    for (var i = maxCodeSize; i > 0; --i)
      total += (uint)numCodes[i] << (maxCodeSize - i);

    while (total != 1U << maxCodeSize) {
      --numCodes[maxCodeSize];
      for (var i = maxCodeSize - 1; i > 0; --i)
        if (numCodes[i] != 0) {
          --numCodes[i];
          numCodes[i + 1] += 2;
          break;
        }

      --total;
    }
  }
}
