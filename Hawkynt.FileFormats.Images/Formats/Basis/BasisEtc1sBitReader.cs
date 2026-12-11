using System;
using System.IO;

namespace FileFormat.Basis;

/// <summary>
/// The LSB-first bit reader of the ETC1S ("BasisLZ") streams — converted from basis_universal's
/// <c>basist::bitwise_decoder</c> (transcoder/basisu_transcoder_internal.h): plain bit fields,
/// Huffman symbols, the chunked VLC and the stored Huffman tables.
/// </summary>
/// <remarks>
/// Upstream quietly feeds zero bytes once the buffer is exhausted, because <c>decode_huffman</c> tops
/// the bit buffer up to 16 bits before looking a code up and the last codes of a stream legitimately
/// sit in fewer bits than that. This reader does the same for the look-ahead, but counts the bits it
/// actually consumed and refuses a stream that consumed more than it holds: basisu's encoder always
/// flushes the final partial byte, so a valid stream never ends early, and a truncated one would
/// otherwise decode zeros into a plausible-looking picture.
/// </remarks>
internal ref struct BasisEtc1sBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;
  private ulong _bitBuffer;
  private int _bitBufferSize;

  public BasisEtc1sBitReader(ReadOnlySpan<byte> data) {
    this._data = data;
    this._position = 0;
    this._bitBuffer = 0;
    this._bitBufferSize = 0;
  }

  /// <summary>The number of bits taken so far, counting the zero padding read beyond the end.</summary>
  public readonly long BitsConsumed => (long)this._position * 8 - this._bitBufferSize;

  private void _Fill(int numBits) {
    while (this._bitBufferSize < numBits) {
      ulong c = this._position < this._data.Length ? this._data[this._position] : 0u;
      ++this._position;
      this._bitBuffer |= c << this._bitBufferSize;
      this._bitBufferSize += 8;
    }
  }

  private void _Remove(int numBits) {
    this._bitBuffer >>= numBits;
    this._bitBufferSize -= numBits;
    if (this.BitsConsumed > (long)this._data.Length * 8)
      throw new InvalidDataException("Basis ETC1S bitstream ended before all of its symbols were read.");
  }

  /// <summary>Reads <paramref name="numBits"/> (0..32) bits — upstream's <c>get_bits</c>.</summary>
  public uint GetBits(int numBits) {
    if (numBits == 0)
      return 0;

    this._Fill(numBits);
    var bits = (uint)(this._bitBuffer & ((1UL << numBits) - 1));
    this._Remove(numBits);
    return bits;
  }

  /// <summary>Reads the chunked variable-length integer — upstream's <c>decode_vlc</c>.</summary>
  public uint DecodeVlc(int chunkBits) {
    var chunkSize = 1U << chunkBits;
    var chunkMask = chunkSize - 1;

    uint v = 0;
    var ofs = 0;
    for (;;) {
      var s = this.GetBits(chunkBits + 1);
      v |= unchecked((s & chunkMask) << ofs);
      ofs += chunkBits;

      if ((s & chunkSize) == 0)
        break;

      if (ofs >= 32)
        throw new InvalidDataException("Basis ETC1S variable-length integer is longer than 32 bits.");
    }

    return v;
  }

  /// <summary>Decodes one symbol — upstream's <c>decode_huffman</c>.</summary>
  public int DecodeHuffman(BasisEtc1sHuffmanTable table) {
    if (!table.IsValid)
      throw new InvalidDataException("Basis ETC1S stream uses a Huffman table that holds no codes.");

    const int fastLookupSize = 1 << BasisEtc1sHuffmanTable.FastLookupBits;
    this._Fill(BasisEtc1sHuffmanTable.MaxSupportedCodeSize);

    int codeLen;
    var sym = table.Lookup[(int)(this._bitBuffer & (fastLookupSize - 1))];
    if (sym > 0) {
      codeLen = sym >> 16;
      sym &= 0xFFFF;
    } else if (sym == 0) {
      // Only reachable through the unused half of a single-symbol table: no code starts with these bits.
      throw new InvalidDataException("Basis ETC1S stream holds a bit pattern that is no Huffman code.");
    } else {
      var tree = table.Tree;
      codeLen = BasisEtc1sHuffmanTable.FastLookupBits;
      do {
        if (codeLen >= BasisEtc1sHuffmanTable.MaxSupportedCodeSize)
          throw new InvalidDataException("Basis ETC1S stream holds a Huffman code longer than 16 bits.");

        var index = ~sym + (int)((this._bitBuffer >> codeLen++) & 1);
        if ((uint)index >= (uint)tree.Length)
          throw new InvalidDataException("Basis ETC1S stream walks off its Huffman tree.");

        sym = tree[index];
      } while (sym < 0);
    }

    this._Remove(codeLen);
    return sym;
  }

  /// <summary>
  /// Reads a stored Huffman table: a 14-bit symbol count, the code-length code sizes in the order of
  /// <see cref="BasisEtc1sHuffmanTable.SortedCodelengthCodes"/>, then the run-length coded code sizes —
  /// upstream's <c>read_huffman_table</c>. A count of zero yields <see cref="BasisEtc1sHuffmanTable.Empty"/>.
  /// </summary>
  public BasisEtc1sHuffmanTable ReadHuffmanTable() {
    var totalUsedSyms = (int)this.GetBits(BasisEtc1sHuffmanTable.MaxSymsLog2);
    if (totalUsedSyms == 0)
      return BasisEtc1sHuffmanTable.Empty;

    Span<byte> codeLengthCodeSizes = stackalloc byte[BasisEtc1sHuffmanTable.TotalCodelengthCodes];
    codeLengthCodeSizes.Clear();

    var numCodelengthCodes = (int)this.GetBits(5);
    if (numCodelengthCodes < 1 || numCodelengthCodes > BasisEtc1sHuffmanTable.TotalCodelengthCodes)
      throw new InvalidDataException("Basis ETC1S Huffman table has an invalid number of code-length codes.");

    var sorted = BasisEtc1sHuffmanTable.SortedCodelengthCodes;
    for (var i = 0; i < numCodelengthCodes; ++i)
      codeLengthCodeSizes[sorted[i]] = (byte)this.GetBits(3);

    var codeLengthTable = BasisEtc1sHuffmanTable.Create(codeLengthCodeSizes);
    if (!codeLengthTable.IsValid)
      throw new InvalidDataException("Basis ETC1S Huffman table has no code-length codes.");

    var codeSizes = new byte[totalUsedSyms];
    var cur = 0;
    while (cur < totalUsedSyms) {
      var c = this.DecodeHuffman(codeLengthTable);
      if (c <= 16)
        codeSizes[cur++] = (byte)c;
      else if (c == BasisEtc1sHuffmanTable.SmallZeroRunCode)
        cur += (int)this.GetBits(BasisEtc1sHuffmanTable.SmallZeroRunExtraBits) + BasisEtc1sHuffmanTable.SmallZeroRunSizeMin;
      else if (c == BasisEtc1sHuffmanTable.BigZeroRunCode)
        cur += (int)this.GetBits(BasisEtc1sHuffmanTable.BigZeroRunExtraBits) + BasisEtc1sHuffmanTable.BigZeroRunSizeMin;
      else {
        if (cur == 0)
          throw new InvalidDataException("Basis ETC1S Huffman table repeats a code size before any was given.");

        var l = c == BasisEtc1sHuffmanTable.SmallRepeatCode
          ? (int)this.GetBits(BasisEtc1sHuffmanTable.SmallRepeatExtraBits) + BasisEtc1sHuffmanTable.SmallRepeatSizeMin
          : (int)this.GetBits(BasisEtc1sHuffmanTable.BigRepeatExtraBits) + BasisEtc1sHuffmanTable.BigRepeatSizeMin;

        var prev = codeSizes[cur - 1];
        if (prev == 0)
          throw new InvalidDataException("Basis ETC1S Huffman table repeats a zero code size.");

        do {
          if (cur >= totalUsedSyms)
            throw new InvalidDataException("Basis ETC1S Huffman table repeat runs past the symbol count.");
          codeSizes[cur++] = prev;
        } while (--l > 0);
      }
    }

    if (cur != totalUsedSyms)
      throw new InvalidDataException("Basis ETC1S Huffman table zero run runs past the symbol count.");

    return BasisEtc1sHuffmanTable.Create(codeSizes);
  }
}
