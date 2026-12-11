using System;
using System.Collections.Generic;

namespace FileFormat.Basis;

/// <summary>
/// The LSB-first bit writer of the ETC1S ("BasisLZ") streams — converted from basis_universal's
/// <c>basisu::bitwise_coder</c> (encoder/basisu_enc.h, <c>emit_huffman_table</c>,
/// <c>end_zero_run</c> and <c>end_nonzero_run</c> in encoder/basisu_enc.cpp). It writes exactly what
/// <see cref="BasisEtc1sBitReader"/> reads.
/// </summary>
internal sealed class BasisEtc1sBitWriter {

  private readonly List<byte> _bytes = [];
  private ulong _bitBuffer;
  private int _bitBufferSize;

  /// <summary>Appends the low <paramref name="numBits"/> (0..32) bits of <paramref name="bits"/>.</summary>
  public void PutBits(uint bits, int numBits) {
    if (numBits == 0)
      return;

    var v = ((ulong)bits << this._bitBufferSize) | this._bitBuffer;
    this._bitBufferSize += numBits;
    while (this._bitBufferSize >= 8) {
      this._bytes.Add((byte)v);
      v >>= 8;
      this._bitBufferSize -= 8;
    }

    this._bitBuffer = v & 0xFF;
  }

  /// <summary>Writes the code of <paramref name="symbol"/> — upstream's <c>put_code</c>.</summary>
  public void PutCode(int symbol, BasisEtc1sHuffmanEncodingTable table) {
    var size = table.CodeSizes[symbol];
    if (size == 0)
      throw new InvalidOperationException($"Huffman symbol {symbol} has no code.");
    this.PutBits(table.Codes[symbol], size);
  }

  /// <summary>Writes the chunked variable-length integer — upstream's <c>put_vlc</c>.</summary>
  public void PutVlc(uint v, int chunkBits) {
    var chunkSize = 1U << chunkBits;
    var chunkMask = chunkSize - 1;
    for (;;) {
      var nextV = v >> chunkBits;
      this.PutBits((v & chunkMask) | (nextV != 0 ? chunkSize : 0), chunkBits + 1);
      if (nextV == 0)
        break;
      v = nextV;
    }
  }

  /// <summary>Pads the last partial byte with zeros and returns everything written — upstream's <c>flush</c> plus <c>get_bytes</c>.</summary>
  public byte[] Finish() {
    if (this._bitBufferSize != 0) {
      this._bytes.Add((byte)this._bitBuffer);
      this._bitBuffer = 0;
      this._bitBufferSize = 0;
    }

    return [.. this._bytes];
  }

  /// <summary>
  /// Stores a Huffman table the way <see cref="BasisEtc1sBitReader.ReadHuffmanTable"/> reads it: the used
  /// symbol count, the code-length code sizes and the run-length coded code sizes — upstream's
  /// <c>emit_huffman_table</c>.
  /// </summary>
  public void EmitHuffmanTable(BasisEtc1sHuffmanEncodingTable table) {
    var codeSizes = table.CodeSizes;
    var totalUsed = table.TotalUsedCodes;
    this.PutBits((uint)totalUsed, BasisEtc1sHuffmanTable.MaxSymsLog2);
    if (totalUsed == 0)
      return;

    // Each entry is a code-length code in the low 6 bits and its extra-bits value above them.
    var syms = new List<int>(totalUsed + 16);
    uint prevCodeLen = uint.MaxValue, zeroRunSize = 0, nonzeroRunSize = 0;

    for (var i = 0; i <= totalUsed; ++i) {
      var codeLen = i == totalUsed ? 0xFFu : codeSizes[i];
      if (codeLen != 0) {
        _EndZeroRun(syms, ref zeroRunSize);

        if (codeLen != prevCodeLen) {
          _EndNonzeroRun(syms, ref nonzeroRunSize, prevCodeLen);
          if (codeLen != 0xFF)
            syms.Add((int)codeLen);
        } else if (++nonzeroRunSize == BasisEtc1sHuffmanTable.BigRepeatSizeMax)
          _EndNonzeroRun(syms, ref nonzeroRunSize, prevCodeLen);
      } else {
        _EndNonzeroRun(syms, ref nonzeroRunSize, prevCodeLen);

        if (++zeroRunSize == BasisEtc1sHuffmanTable.BigZeroRunSizeMax)
          _EndZeroRun(syms, ref zeroRunSize);
      }

      prevCodeLen = codeLen;
    }

    Span<uint> histogram = stackalloc uint[BasisEtc1sHuffmanTable.TotalCodelengthCodes];
    histogram.Clear();
    foreach (var s in syms)
      ++histogram[s & 63];

    var ct = BasisEtc1sHuffmanEncodingTable.Create(histogram, 7);

    var sorted = BasisEtc1sHuffmanTable.SortedCodelengthCodes;
    int totalCodelengthCodes;
    for (totalCodelengthCodes = sorted.Length; totalCodelengthCodes > 0; --totalCodelengthCodes)
      if (ct.CodeSizes[sorted[totalCodelengthCodes - 1]] != 0)
        break;

    this.PutBits((uint)totalCodelengthCodes, 5);
    for (var i = 0; i < totalCodelengthCodes; ++i)
      this.PutBits(ct.CodeSizes[sorted[i]], 3);

    foreach (var s in syms) {
      int l = s & 63, e = s >> 6;
      this.PutCode(l, ct);

      switch (l) {
        case BasisEtc1sHuffmanTable.SmallZeroRunCode:
          this.PutBits((uint)e, BasisEtc1sHuffmanTable.SmallZeroRunExtraBits);
          break;
        case BasisEtc1sHuffmanTable.BigZeroRunCode:
          this.PutBits((uint)e, BasisEtc1sHuffmanTable.BigZeroRunExtraBits);
          break;
        case BasisEtc1sHuffmanTable.SmallRepeatCode:
          this.PutBits((uint)e, BasisEtc1sHuffmanTable.SmallRepeatExtraBits);
          break;
        case BasisEtc1sHuffmanTable.BigRepeatCode:
          this.PutBits((uint)e, BasisEtc1sHuffmanTable.BigRepeatExtraBits);
          break;
      }
    }
  }

  // end_nonzero_run
  private static void _EndNonzeroRun(List<int> syms, ref uint runSize, uint len) {
    if (runSize != 0) {
      if (runSize < BasisEtc1sHuffmanTable.SmallRepeatSizeMin) {
        while (runSize-- != 0)
          syms.Add((int)len);
      } else if (runSize <= BasisEtc1sHuffmanTable.SmallRepeatSizeMax)
        syms.Add(BasisEtc1sHuffmanTable.SmallRepeatCode | (int)((runSize - BasisEtc1sHuffmanTable.SmallRepeatSizeMin) << 6));
      else
        syms.Add(BasisEtc1sHuffmanTable.BigRepeatCode | (int)((runSize - BasisEtc1sHuffmanTable.BigRepeatSizeMin) << 6));
    }

    runSize = 0;
  }

  // end_zero_run
  private static void _EndZeroRun(List<int> syms, ref uint runSize) {
    if (runSize != 0) {
      if (runSize < BasisEtc1sHuffmanTable.SmallZeroRunSizeMin) {
        while (runSize-- != 0)
          syms.Add(0);
      } else if (runSize <= BasisEtc1sHuffmanTable.SmallZeroRunSizeMax)
        syms.Add(BasisEtc1sHuffmanTable.SmallZeroRunCode | (int)((runSize - BasisEtc1sHuffmanTable.SmallZeroRunSizeMin) << 6));
      else
        syms.Add(BasisEtc1sHuffmanTable.BigZeroRunCode | (int)((runSize - BasisEtc1sHuffmanTable.BigZeroRunSizeMin) << 6));
    }

    runSize = 0;
  }
}
