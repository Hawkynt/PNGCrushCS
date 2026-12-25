using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>
/// RealVideo 6 coefficient coding: 4x4 groups of four 2x2 sub-groups, each sub-group a descriptor of
/// its four levels with escapes for large ones, dequantised as they are read.
/// </summary>
/// <remarks>Converted from FFmpeg's <c>libavcodec/rv60dec.c</c> (LGPL-2.1-or-later).</remarks>
internal sealed class Rv60Coefficients {

  /// <summary>Luma coefficients: up to 16x16, or sixteen 4x4 blocks one after another.</summary>
  internal readonly short[] Luma = new short[256];

  /// <summary>Cb coefficients: up to 8x8, or four 4x4 blocks one after another.</summary>
  internal readonly short[] Cb = new short[64];

  /// <summary>Cr coefficients, laid out like <see cref="Cb"/>.</summary>
  internal readonly short[] Cr = new short[64];

  /// <summary>Joins the four 6-bit pattern symbols of a 16x16 cluster into its 24-bit coded-block pattern.</summary>
  internal static int CombinePattern16(int s0, int s1, int s2, int s3)
    => ((s0 & 0x03) << 0) + ((s0 & 0x0C) << 2) + ((s0 & 0x10) << 12) + ((s0 & 0x20) << 15)
     + ((s1 & 0x03) << 2) + ((s1 & 0x0C) << 4) + ((s1 & 0x10) << 13) + ((s1 & 0x20) << 16)
     + ((s2 & 0x03) << 8) + ((s2 & 0x0C) << 10) + ((s2 & 0x10) << 14) + ((s2 & 0x20) << 17)
     + ((s3 & 0x03) << 10) + ((s3 & 0x0C) << 12) + ((s3 & 0x10) << 15) + ((s3 & 0x20) << 18);

  /// <summary>Splits a 24-bit coded-block pattern back into its four symbols.</summary>
  internal static (int S0, int S1, int S2, int S3) SplitPattern16(int pattern) {
    int Symbol(int lumaLow, int lumaHigh, int cb, int cr)
      => ((pattern >> lumaLow) & 3) | (((pattern >> lumaHigh) & 3) << 2) | (((pattern >> cb) & 1) << 4) | (((pattern >> cr) & 1) << 5);

    return (Symbol(0, 4, 16, 20), Symbol(2, 6, 17, 21), Symbol(8, 12, 18, 22), Symbol(10, 14, 19, 23));
  }

  internal static Rv60CoefficientCodes CodesFor(bool isIntra, int tableQuantiser)
    => isIntra
      ? Rv60CodeBooks.Intra[Rv60Tables.QuantiserToSet[tableQuantiser + 32]]
      : Rv60CodeBooks.Inter[Rv60Tables.QuantiserToSet[tableQuantiser]];

  internal static short Dequantise(int level, int step) => unchecked((short)((level * step + 8) >> 4));

  private static int _ReadLevel(ref Rv60BitReader reader, Rv60CoefficientCodes codes, int level, int escape) {
    if (level != escape)
      return level != 0 && reader.ReadBit() != 0 ? -level : level;

    var symbol = codes.Escape.Read(ref reader);
    var value = escape;
    if (symbol > 23) {
      var bits = symbol - 23;
      value += (1 << bits) + reader.ReadBits(bits) + 22;
    } else
      value += symbol;

    return reader.ReadBit() != 0 ? -value : value;
  }

  private static void _Read2x2(
    ref Rv60BitReader reader, Rv60CoefficientCodes codes, Span<short> block, int stride, bool transposed,
    int descriptor, int dcStep, int acStep) {
    if (descriptor == 0)
      return;

    var levels = Rv60Tables.DescriptorLevels.Slice((descriptor - 1) * 4, 4);
    block[0] = Dequantise(_ReadLevel(ref reader, codes, levels[0], 3), dcStep);
    if (!transposed) {
      block[1] = Dequantise(_ReadLevel(ref reader, codes, levels[1], 2), acStep);
      block[stride] = Dequantise(_ReadLevel(ref reader, codes, levels[2], 2), acStep);
    } else {
      block[stride] = Dequantise(_ReadLevel(ref reader, codes, levels[1], 2), acStep);
      block[1] = Dequantise(_ReadLevel(ref reader, codes, levels[2], 2), acStep);
    }

    block[stride + 1] = Dequantise(_ReadLevel(ref reader, codes, levels[3], 2), acStep);
  }

  /// <summary>Reads one 4x4 group; <paramref name="dcStep"/> applies to its first coefficient only.</summary>
  private static void _Read4x4(
    ref Rv60BitReader reader, Rv60CoefficientCodes codes, bool isLuma, Span<short> block, int stride, int dcStep, int acStep) {
    var kind = isLuma ? 0 : 1;
    var first = codes.First[kind].Read(ref reader);
    var descriptor = first >> 3;
    if (descriptor != 0)
      _Read2x2(ref reader, codes, block, stride, false, descriptor, dcStep, acStep);

    if ((first & 4) != 0)
      _Read2x2(ref reader, codes, block[2..], stride, false, codes.Middle[kind].Read(ref reader), acStep, acStep);
    if ((first & 2) != 0)
      _Read2x2(ref reader, codes, block[(2 * stride)..], stride, true, codes.Middle[kind].Read(ref reader), acStep, acStep);
    if ((first & 1) != 0)
      _Read2x2(ref reader, codes, block[(2 * stride + 2)..], stride, false, codes.Last[kind].Read(ref reader), acStep, acStep);
  }

  private static (int Luma, int ChromaDc, int ChromaAc) _Steps(int quantiser) {
    var steps = Rv60Tables.QuantiserStep;
    return (steps[quantiser], steps[Rv60Tables.ChromaDcQuantiser[quantiser]], steps[Rv60Tables.ChromaAcQuantiser[quantiser]]);
  }

  internal void Read4x4In16x16(ref Rv60BitReader reader, bool isIntra, int quantiser, int tableQuantiser, int pattern) {
    var codes = CodesFor(isIntra, tableQuantiser);
    var (luma, chromaDc, chromaAc) = _Steps(quantiser);

    Array.Clear(this.Luma);
    for (var i = 0; i < 16; ++i)
      if (((pattern >> i) & 1) != 0)
        _Read4x4(ref reader, codes, true, this.Luma.AsSpan(i * 16), 4, luma, luma);

    Array.Clear(this.Cb);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (16 + i)) & 1) != 0)
        _Read4x4(ref reader, codes, false, this.Cb.AsSpan(i * 16), 4, chromaDc, chromaAc);

    Array.Clear(this.Cr);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (20 + i)) & 1) != 0)
        _Read4x4(ref reader, codes, false, this.Cr.AsSpan(i * 16), 4, chromaDc, chromaAc);
  }

  internal void Read8x8(ref Rv60BitReader reader, bool isIntra, int quantiser, int tableQuantiser, int pattern, bool separate4x4) {
    var codes = CodesFor(isIntra, tableQuantiser);
    var (luma, chromaDc, chromaAc) = _Steps(quantiser);

    this.Luma.AsSpan(0, 64).Clear();
    for (var i = 0; i < 4; ++i) {
      if (((pattern >> i) & 1) == 0)
        continue;

      var (offset, stride) = separate4x4 ? (i * 16, 4) : ((i & 1) * 4 + (i & 2) * 2 * 8, 8);
      _Read4x4(ref reader, codes, true, this.Luma.AsSpan(offset), stride, luma, luma);
    }

    if (((pattern >> 4) & 1) != 0) {
      this.Cb.AsSpan(0, 16).Clear();
      _Read4x4(ref reader, codes, false, this.Cb, 4, chromaDc, chromaAc);
    }

    if (((pattern >> 5) & 1) != 0) {
      this.Cr.AsSpan(0, 16).Clear();
      _Read4x4(ref reader, codes, false, this.Cr, 4, chromaDc, chromaAc);
    }
  }

  internal void Read16x16(ref Rv60BitReader reader, bool isIntra, int quantiser, int tableQuantiser, int pattern) {
    var codes = CodesFor(isIntra, tableQuantiser);
    var (luma, chromaDc, chromaAc) = _Steps(quantiser);

    Array.Clear(this.Luma);
    for (var i = 0; i < 16; ++i)
      if (((pattern >> i) & 1) != 0)
        _Read4x4(ref reader, codes, true, this.Luma.AsSpan((i & 3) * 4 + (i >> 2) * 4 * 16), 16, luma, luma);

    Array.Clear(this.Cb);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (16 + i)) & 1) != 0)
        _Read4x4(ref reader, codes, false, this.Cb.AsSpan((i & 1) * 4 + (i & 2) * 2 * 8), 8, i == 0 ? chromaDc : chromaAc, chromaAc);

    Array.Clear(this.Cr);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (20 + i)) & 1) != 0)
        _Read4x4(ref reader, codes, false, this.Cr.AsSpan((i & 1) * 4 + (i & 2) * 2 * 8), 8, i == 0 ? chromaDc : chromaAc, chromaAc);
  }
}
