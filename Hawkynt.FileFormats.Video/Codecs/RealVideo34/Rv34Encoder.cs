using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>Writes bits most significant first, as RealVideo 3 and 4 read them.</summary>
internal sealed class Rv34BitWriter {

  private readonly List<byte> _bytes = [];
  private int _accumulator;
  private int _count;

  internal void Write(int value, int bits) {
    for (var i = bits - 1; i >= 0; --i) {
      this._accumulator = (this._accumulator << 1) | ((value >> i) & 1);
      if (++this._count == 8) {
        this._bytes.Add((byte)this._accumulator);
        this._accumulator = this._count = 0;
      }
    }
  }

  internal void WriteBit(bool value) => this.Write(value ? 1 : 0, 1);

  /// <summary>The interleaved exp-Golomb code <c>get_interleaved_ue_golomb</c> reads.</summary>
  internal void WriteInterleavedUnsigned(int value) {
    var code = (uint)value + 1;
    var top = 31 - System.Numerics.BitOperations.LeadingZeroCount(code);
    for (var i = top - 1; i >= 0; --i) {
      this.Write(0, 1);
      this.Write((int)(code >> i) & 1, 1);
    }

    this.Write(1, 1);
  }

  internal void WriteInterleavedSigned(int value)
    => this.WriteInterleavedUnsigned(value > 0 ? 2 * value - 1 : -2 * value);

  internal void WriteVlc(Rv34Vlc vlc, int symbol) {
    if (!vlc.TryGetCode(symbol, out var code, out var length))
      throw new InvalidOperationException($"The RealVideo code table has no code for symbol {symbol}.");
    this.Write(code, length);
  }

  /// <summary>Ends the slice with a one bit and zero padding, so the decoder never mistakes the last macroblock for padding.</summary>
  internal byte[] Finish() {
    this.Write(1, 1);
    if (this._count != 0)
      this.Write(0, 8 - this._count);
    return [.. this._bytes];
  }
}

/// <summary>
/// A RealVideo 3 or 4 picture writer: intra pictures of 16x16-predicted macroblocks, and predicted pictures
/// of skipped or residual-coded macroblocks that use the co-located block of the previous picture.
/// </summary>
/// <remarks>
/// Written from the bitstream syntax the decoder in this folder reads (FFmpeg's <c>rv34.c</c>, <c>rv30.c</c>,
/// <c>rv40.c</c>); RealNetworks' encoders use the full set of tools — 4x4 intra prediction, motion search,
/// B pictures, multiple slices — which this one leaves out. Reconstruction uses the decoder's own
/// prediction and inverse transform routines on the dequantised levels, so it matches what any decoder holds;
/// the forward transform and quantisation are this writer's own (any choice is valid there).
/// </remarks>
internal sealed class Rv34Encoder {

  private readonly bool _rv30;
  private readonly int _width;
  private readonly int _height;
  private readonly int _mbWidth;
  private readonly int _mbHeight;
  private readonly int _quant;
  private readonly int[] _mbType;

  // RealVideo's basis (rv34_row_transform): sample = M C M^T / 1024.
  private static readonly int[,] _M = { { 13, 17, 13, 7 }, { 13, 7, -13, -17 }, { 13, -7, -13, 17 }, { 13, -17, 13, -7 } };

  internal Rv34Encoder(bool rv30, int width, int height, int quant) {
    this._rv30 = rv30;
    this._width = width;
    this._height = height;
    this._mbWidth = (width + 15) >> 4;
    this._mbHeight = (height + 15) >> 4;
    this._quant = quant;
    this._mbType = new int[this._mbWidth * this._mbHeight];
  }

  /// <summary>Encodes one picture as a single slice.</summary>
  /// <param name="source">The picture, padded to whole macroblocks.</param>
  /// <param name="reference">The previous picture as the decoder holds it, or null for an intra picture.</param>
  /// <param name="pts">The picture's number, written as the 13-bit timestamp.</param>
  internal byte[] Encode(Rv34Picture source, Rv34Picture? reference, int pts) {
    var writer = new Rv34BitWriter();
    var intra = reference == null;
    this._WriteSliceHeader(writer, intra, pts);

    var recon = new Rv34Picture(this._width, this._height);
    var skipRun = 0;
    for (var mbY = 0; mbY < this._mbHeight; ++mbY)
      for (var mbX = 0; mbX < this._mbWidth; ++mbX) {
        if (intra) {
          this._EncodeIntra16(writer, source, recon, mbX, mbY);
          continue;
        }

        var cbp = this._PredictedResidual(source, reference!, recon, mbX, mbY, out var levels);
        var pos = mbX + mbY * this._mbWidth;
        this._mbType[pos] = Rv34Decoder.MbP16x16; // skipped macroblocks count as 16x16 for the type context
        if (cbp == 0) {
          if (this._rv30)
            writer.WriteInterleavedUnsigned(0);
          else
            ++skipRun;
          continue;
        }

        if (this._rv30)
          writer.WriteInterleavedUnsigned(1);
        else {
          writer.WriteInterleavedUnsigned(skipRun);
          skipRun = 0;
          var vlc = Rv40Codes.PType[Rv40Tables.BlockNumToPtypeVlcNum[this._PreviousType(mbX, mbY)]];
          writer.WriteVlc(vlc, Rv34Decoder.MbP16x16);
        }

        writer.WriteInterleavedSigned(0);
        writer.WriteInterleavedSigned(0);
        this._WriteInterResidual(writer, cbp, levels);
      }

    if (!this._rv30 && skipRun > 0)
      writer.WriteInterleavedUnsigned(skipRun);

    return writer.Finish();
  }

  // ---------------------------------------------------------------- headers

  private void _WriteSliceHeader(Rv34BitWriter writer, bool intra, int pts) {
    var macroblocks = this._mbWidth * this._mbHeight;
    if (this._rv30) {
      writer.Write(0, 3);
      writer.Write(intra ? 0 : 2, 2);
      writer.Write(0, 1);
      writer.Write(this._quant, 5);
      writer.Write(0, 1);
      writer.Write(pts & 0x1FFF, 13);
      writer.Write(0, Rv34SliceHeader.RprBits(0)); // size index zero: the container's size
      writer.Write(0, Rv34SliceHeader.StartBits(macroblocks));
      writer.Write(0, 1);
      return;
    }

    writer.Write(0, 1);
    writer.Write(intra ? 0 : 2, 2);
    writer.Write(this._quant, 5);
    writer.Write(0, 2);
    writer.Write(0, 2); // code-set modifier
    writer.Write(0, 1);
    writer.Write(pts & 0x1FFF, 13);
    if (intra) {
      _WriteDimension(writer, this._width, Rv40Tables.StandardWidths, false);
      _WriteDimension(writer, this._height, Rv40Tables.StandardHeights, true);
    } else
      writer.Write(1, 1); // same size as before
    writer.Write(0, Rv34SliceHeader.StartBits(macroblocks));
  }

  /// <summary>The inverse of <c>get_dimension</c>: a standard size's index, or escaped multiples of four.</summary>
  private static void _WriteDimension(Rv34BitWriter writer, int value, int[] standard, bool heights) {
    for (var i = 0; i < 6; ++i)
      if (standard[i] == value) {
        writer.Write(i, 3);
        return;
      }

    // Heights 6 and 7 escape to a second table half: 6 -> {180, 360}, 7 -> {576, escape}.
    if (heights) {
      if (value == standard[8] || value == standard[9]) {
        writer.Write(6, 3);
        writer.Write(value == standard[9] ? 1 : 0, 1);
        return;
      }

      if (value == standard[10]) {
        writer.Write(7, 3);
        writer.Write(0, 1);
        return;
      }

      writer.Write(7, 3);
      writer.Write(1, 1);
    } else if (standard[6] == value) {
      writer.Write(6, 3);
      return;
    } else
      writer.Write(7, 3);

    var units = value >> 2;
    while (units >= 255) {
      writer.Write(255, 8);
      units -= 255;
    }

    writer.Write(units, 8);
  }

  /// <summary>The type context <c>rv40_decode_mb_info</c> derives from the neighbours, for a single-slice picture.</summary>
  private int _PreviousType(int mbX, int mbY) {
    var pos = mbX + mbY * this._mbWidth;
    if (mbY > 0) {
      Span<int> blocks = stackalloc int[Rv34Decoder.MbTypes];
      if (mbX > 0)
        ++blocks[this._mbType[pos - 1]];
      ++blocks[this._mbType[pos - this._mbWidth]];
      if (mbX + 1 < this._mbWidth)
        ++blocks[this._mbType[pos - this._mbWidth + 1]];
      if (mbX > 0)
        ++blocks[this._mbType[pos - this._mbWidth - 1]];
      int count = 0, previous = 0;
      for (var i = 0; i < Rv34Decoder.MbTypes; ++i)
        if (blocks[i] > count) {
          count = blocks[i];
          previous = i;
          if (count > 1)
            break;
        }
      return previous;
    }

    return mbX > 0 ? this._mbType[pos - 1] : 0;
  }

  // ---------------------------------------------------------------- transform and quantisation

  /// <summary>Forward transform of a 4x4 residual into the decoder's coefficient scale.</summary>
  private static void _Forward(ReadOnlySpan<int> residual, Span<double> coefficients, double scale) {
    for (var j = 0; j < 4; ++j)
      for (var k = 0; k < 4; ++k) {
        double sum = 0;
        for (var i = 0; i < 4; ++i)
          for (var n = 0; n < 4; ++n)
            sum += _M[i, j] * residual[i * 4 + n] * _M[n, k];
        coefficients[j * 4 + k] = sum * scale;
      }
  }

  private const double _AC_SCALE = 1024.0 / (676.0 * 676.0);
  private const double _DC_SCALE = 2048.0 / (3.0 * 676.0 * 676.0);
  private const int _MAX_LEVEL = 2047;

  private static int _Quantise(double value, int q, double rounding) {
    var level = (int)(Math.Abs(value) * 16.0 / q + rounding);
    level = Math.Min(level, _MAX_LEVEL);
    return value < 0 ? -level : level;
  }

  private static short _Dequantise(int level, int q) => (short)((level * q + 8) >> 4);

  // ---------------------------------------------------------------- block coding (inverse of rv34_decode_block)

  private static int _Code(int level, int escape) => Math.Min(Math.Abs(level), escape);

  private static void _WriteCoefficient(Rv34BitWriter writer, int level, int escape, Rv34Vlc vlc) {
    if (level == 0)
      return;

    var magnitude = Math.Abs(level);
    if (magnitude >= escape) {
      var extra = magnitude - escape;
      if (extra <= 23)
        writer.WriteVlc(vlc, extra);
      else {
        var rest = extra - 22;
        var k = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)rest);
        writer.WriteVlc(vlc, 23 + k);
        writer.Write(rest & ((1 << k) - 1), k);
      }
    }

    writer.WriteBit(level < 0);
  }

  /// <summary>Writes a 4x4 block of levels (raster order) as four 2x2 groups.</summary>
  /// <returns>Whether the decoder will treat the block as having more than a DC coefficient.</returns>
  private static bool _WriteBlock(Rv34BitWriter writer, ReadOnlySpan<int> levels, Rv34VlcSet vlcs, int fc, int sc) {
    var pattern = (_Any(levels, 2, 3, 6, 7) ? 4 : 0) | (_Any(levels, 8, 9, 12, 13) ? 2 : 0) | (_Any(levels, 10, 11, 14, 15) ? 1 : 0);
    var flags = (_Code(levels[0], 3) << 6) | (_Code(levels[1], 2) << 4) | (_Code(levels[4], 2) << 2) | _Code(levels[5], 2);
    writer.WriteVlc(vlcs.FirstPattern[fc], (flags << 3) | pattern);
    _WriteCoefficient(writer, levels[0], 3, vlcs.Coefficient);
    _WriteCoefficient(writer, levels[1], 2, vlcs.Coefficient);
    _WriteCoefficient(writer, levels[4], 2, vlcs.Coefficient);
    _WriteCoefficient(writer, levels[5], 2, vlcs.Coefficient);

    if ((pattern & 4) != 0)
      _WriteGroup(writer, levels, 2, 3, 6, 7, vlcs.SecondPattern[sc], vlcs.Coefficient);
    if ((pattern & 2) != 0)
      _WriteGroup(writer, levels, 8, 12, 9, 13, vlcs.SecondPattern[sc], vlcs.Coefficient);
    if ((pattern & 1) != 0)
      _WriteGroup(writer, levels, 10, 11, 14, 15, vlcs.ThirdPattern[sc], vlcs.Coefficient);

    return (flags & 0x3F) != 0 || pattern != 0;
  }

  private static void _WriteGroup(Rv34BitWriter writer, ReadOnlySpan<int> levels, int a, int b, int c, int d, Rv34Vlc pattern, Rv34Vlc coefficient) {
    var flags = (_Code(levels[a], 3) << 6) | (_Code(levels[b], 2) << 4) | (_Code(levels[c], 2) << 2) | _Code(levels[d], 2);
    writer.WriteVlc(pattern, flags);
    _WriteCoefficient(writer, levels[a], 3, coefficient);
    _WriteCoefficient(writer, levels[b], 2, coefficient);
    _WriteCoefficient(writer, levels[c], 2, coefficient);
    _WriteCoefficient(writer, levels[d], 2, coefficient);
  }

  private static bool _Any(ReadOnlySpan<int> levels, int a, int b, int c, int d)
    => levels[a] != 0 || levels[b] != 0 || levels[c] != 0 || levels[d] != 0;

  private static bool _AnyNonZero(ReadOnlySpan<int> levels) {
    foreach (var level in levels)
      if (level != 0)
        return true;
    return false;
  }

  /// <summary>The inverse of <c>rv34_decode_cbp</c>.</summary>
  private static void _WriteCbp(Rv34BitWriter writer, int cbp, Rv34VlcSet vlcs, int table) {
    ReadOnlySpan<int> shifts = [0, 2, 8, 10];
    var pattern = 0;
    for (var s = 0; s < 4; ++s)
      if (((cbp >> shifts[s]) & 0x33) != 0)
        pattern |= 8 >> s;

    var chroma = 0;
    var bits = new List<int>();
    for (var i = 0; i < 4; ++i) {
      var cb = (cbp >> (16 + i)) & 1;
      var cr = (cbp >> (20 + i)) & 1;
      var t = cb + cr;
      chroma |= t << (6 - 2 * i);
      if (t == 1)
        bits.Add(cb); // the extra bit selects mask 0x010000 (Cb) when one, 0x100000 (Cr) when zero
    }

    writer.WriteVlc(vlcs.CbpPattern[table], (chroma << 4) | pattern);
    var ones = Rv34Tables.CountOnes[pattern];
    for (var s = 0; s < 4; ++s)
      if ((pattern & (8 >> s)) != 0)
        writer.WriteVlc(vlcs.Cbp[table, ones], (cbp >> shifts[s]) & 0x33);
    foreach (var bit in bits)
      writer.Write(bit, 1);
  }

  // ---------------------------------------------------------------- intra 16x16 macroblocks

  private void _EncodeIntra16(Rv34BitWriter writer, Rv34Picture source, Rv34Picture recon, int mbX, int mbY) {
    var up = mbY > 0;
    var left = mbX > 0;
    var ls = recon.LumaStride;
    var lumaAt = recon.LumaOrigin + mbY * 16 * ls + mbX * 16;

    // Pick the prediction closest to the source.
    var bestType = 0;
    var bestCost = long.MaxValue;
    for (var t = 0; t < 4; ++t) {
      var mode = _AdjustPred16(Rv34IntraPrediction.FromItype16[t], up, left);
      Rv34IntraPrediction.Predict16x16(mode, recon.Luma, lumaAt, ls);
      long cost = 0;
      for (var y = 0; y < 16; ++y)
        for (var x = 0; x < 16; ++x)
          cost += Math.Abs(source.Luma[lumaAt + y * ls + x] - recon.Luma[lumaAt + y * ls + x]);
      if (cost < bestCost) {
        bestCost = cost;
        bestType = t;
      }
    }

    var lumaMode = _AdjustPred16(Rv34IntraPrediction.FromItype16[bestType], up, left);
    Rv34IntraPrediction.Predict16x16(lumaMode, recon.Luma, lumaAt, ls);

    var quant = this._quant;
    var qDcIndex = this._rv30 ? Rv30Tables.LumaDcQuant[quant] : Rv40Tables.LumaDcQuant[quant];
    int qDc = Rv34Tables.QscaleTab[qDcIndex], qAc = Rv34Tables.QscaleTab[quant];

    // Per 4x4 block: the full transform; the DCs go to the second-stage block.
    var acLevels = new int[16][];
    Span<double> dcTargets = stackalloc double[16];
    Span<int> residual = stackalloc int[16];
    Span<double> coefficients = stackalloc double[16];
    var cbp = 0;
    for (var b = 0; b < 16; ++b) {
      int bx = b & 3, by = b >> 2;
      _Residual(source.Luma, recon.Luma, lumaAt + by * 4 * ls + bx * 4, ls, residual);
      _Forward(residual, coefficients, _AC_SCALE);
      dcTargets[by * 4 + bx] = coefficients[0];
      var levels = new int[16];
      for (var i = 1; i < 16; ++i)
        levels[i] = _Quantise(coefficients[i], qAc, 1.0 / 3);
      acLevels[b] = levels;
      if (_AnyNonZero(levels))
        cbp |= 1 << b;
    }

    // Second stage: the DC block, transformed so that rv34_inv_transform_noround gives the DCs back.
    Span<double> dcCoefficients = stackalloc double[16];
    for (var j = 0; j < 4; ++j)
      for (var k = 0; k < 4; ++k) {
        double sum = 0;
        for (var i = 0; i < 4; ++i)
          for (var n = 0; n < 4; ++n)
            sum += _M[i, j] * dcTargets[i * 4 + n] * _M[n, k];
        dcCoefficients[j * 4 + k] = sum * _DC_SCALE;
      }

    var dcLevels = new int[16];
    for (var i = 0; i < 16; ++i)
      dcLevels[i] = _Quantise(dcCoefficients[i], i is 0 or 1 or 4 ? qDc : qAc, 0.5);

    // Chroma: predicted with the same type (plane becomes DC), each 4x4 block coded on its own.
    var chromaType = Rv34IntraPrediction.FromItype16[bestType];
    if (chromaType == Rv34PredBlock.Plane)
      chromaType = Rv34PredBlock.Dc;
    var chromaMode = _AdjustPred16(chromaType, up, left);
    var cs = recon.ChromaStride;
    var chromaAt = recon.ChromaOrigin + mbY * 8 * cs + mbX * 8;
    int qcDc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[32 + quant]], qcAc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[quant]];
    var chromaLevels = new int[8][];
    for (var plane = 0; plane < 2; ++plane) {
      var target = plane == 0 ? recon.Cb : recon.Cr;
      var original = plane == 0 ? source.Cb : source.Cr;
      Rv34IntraPrediction.Predict8x8(chromaMode, target, chromaAt, cs);
      for (var i = 0; i < 4; ++i) {
        var at = chromaAt + (i & 1) * 4 + (i & 2) * 2 * cs;
        chromaLevels[plane * 4 + i] = _ChromaLevels(original, target, at, cs, qcDc, qcAc);
        if (_AnyNonZero(chromaLevels[plane * 4 + i]))
          cbp |= 1 << (16 + plane * 4 + i);
      }
    }

    // Bits: header, pattern, DC block, luma AC blocks, chroma blocks.
    writer.Write(1, 1);
    writer.Write(bestType, 2);
    var vlcs = Rv34VlcSet.Choose(quant, 0, false);
    _WriteCbp(writer, cbp, vlcs, 1);
    var dcHasAc = _WriteBlock(writer, dcLevels, vlcs, 3, 0);

    // Reconstruction exactly as rv34_output_i16x16 performs it.
    var block16 = new short[16];
    for (var i = 0; i < 16; ++i)
      block16[i] = _Dequantise(dcLevels[i], i is 0 or 1 or 4 ? qDc : qAc);
    if (dcHasAc)
      Rv34Dsp.InverseTransformNoRound(block16);
    else
      Rv34Dsp.InverseTransformDcNoRound(block16);

    var block = new short[16];
    for (var b = 0; b < 16; ++b) {
      int bx = b & 3, by = b >> 2;
      var at = lumaAt + by * 4 * ls + bx * 4;
      int dc = block16[b];
      if ((cbp & (1 << b)) != 0) {
        _WriteBlock(writer, acLevels[b], vlcs, 2, 0);
        for (var i = 1; i < 16; ++i)
          block[i] = _Dequantise(acLevels[b][i], qAc);
        block[0] = (short)dc;
        Rv34Dsp.IdctAdd(recon.Luma, at, ls, block);
      } else
        Rv34Dsp.IdctDcAdd(recon.Luma, at, ls, dc);
    }

    _WriteChroma(writer, recon, chromaAt, cbp >> 16, chromaLevels, vlcs, 0, qcDc, qcAc);
  }

  private static int[] _ChromaLevels(byte[] original, byte[] prediction, int at, int stride, int qDc, int qAc) {
    Span<int> residual = stackalloc int[16];
    Span<double> coefficients = stackalloc double[16];
    _Residual(original, prediction, at, stride, residual);
    _Forward(residual, coefficients, _AC_SCALE);
    var levels = new int[16];
    for (var i = 0; i < 16; ++i)
      levels[i] = _Quantise(coefficients[i], i == 0 ? qDc : qAc, i == 0 ? 0.5 : 1.0 / 3);
    return levels;
  }

  private static void _WriteChroma(
    Rv34BitWriter writer, Rv34Picture recon, int chromaAt, int cbp, int[][] levels, Rv34VlcSet vlcs, int fc, int qDc, int qAc) {
    var cs = recon.ChromaStride;
    for (var plane = 0; plane < 2; ++plane) {
      var target = plane == 0 ? recon.Cb : recon.Cr;
      for (var i = 0; i < 4; ++i, cbp >>= 1) {
        if ((cbp & 1) == 0)
          continue;
        var at = chromaAt + (i & 1) * 4 + (i & 2) * 2 * cs;
        _WriteAndReconstruct(writer, levels[plane * 4 + i], vlcs, fc, 1, target, at, cs, qDc, qAc);
      }
    }
  }

  /// <summary>Writes a block and adds it to the reconstruction as <c>rv34_process_block</c> does.</summary>
  private static void _WriteAndReconstruct(
    Rv34BitWriter writer, int[] levels, Rv34VlcSet vlcs, int fc, int sc, byte[] plane, int at, int stride, int qDc, int qAc) {
    var hasAc = _WriteBlock(writer, levels, vlcs, fc, sc);
    var block = new short[16];
    for (var i = 0; i < 16; ++i)
      block[i] = _Dequantise(levels[i], i == 0 ? qDc : qAc);
    if (hasAc)
      Rv34Dsp.IdctAdd(plane, at, stride, block);
    else
      Rv34Dsp.IdctDcAdd(plane, at, stride, block[0]);
  }

  private static void _Residual(byte[] original, byte[] prediction, int at, int stride, Span<int> residual) {
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x)
        residual[y * 4 + x] = original[at + y * stride + x] - prediction[at + y * stride + x];
  }

  private static Rv34PredBlock _AdjustPred16(Rv34PredBlock mode, bool up, bool left) {
    if (!up && !left)
      return Rv34PredBlock.Dc128;
    if (!up) {
      if (mode is Rv34PredBlock.Plane or Rv34PredBlock.Vertical) mode = Rv34PredBlock.Horizontal;
      if (mode == Rv34PredBlock.Dc) mode = Rv34PredBlock.LeftDc;
    } else if (!left) {
      if (mode is Rv34PredBlock.Plane or Rv34PredBlock.Horizontal) mode = Rv34PredBlock.Vertical;
      if (mode == Rv34PredBlock.Dc) mode = Rv34PredBlock.TopDc;
    }

    return mode;
  }

  // ---------------------------------------------------------------- predicted macroblocks

  /// <summary>
  /// Copies the co-located block of the reference into the reconstruction and quantises what is left.
  /// </summary>
  /// <returns>The coded-block pattern; zero means the macroblock is sent as skipped.</returns>
  private int _PredictedResidual(Rv34Picture source, Rv34Picture reference, Rv34Picture recon, int mbX, int mbY, out int[][] levels) {
    var ls = recon.LumaStride;
    var cs = recon.ChromaStride;
    var lumaAt = recon.LumaOrigin + mbY * 16 * ls + mbX * 16;
    var chromaAt = recon.ChromaOrigin + mbY * 8 * cs + mbX * 8;
    for (var y = 0; y < 16; ++y)
      Array.Copy(reference.Luma, lumaAt + y * ls, recon.Luma, lumaAt + y * ls, 16);
    for (var y = 0; y < 8; ++y) {
      Array.Copy(reference.Cb, chromaAt + y * cs, recon.Cb, chromaAt + y * cs, 8);
      Array.Copy(reference.Cr, chromaAt + y * cs, recon.Cr, chromaAt + y * cs, 8);
    }

    var quant = this._quant;
    int qAc = Rv34Tables.QscaleTab[quant];
    int qcDc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[32 + quant]], qcAc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[quant]];
    levels = new int[24][];
    var cbp = 0;
    Span<int> residual = stackalloc int[16];
    Span<double> coefficients = stackalloc double[16];
    for (var b = 0; b < 16; ++b) {
      var at = lumaAt + (b >> 2) * 4 * ls + (b & 3) * 4;
      _Residual(source.Luma, recon.Luma, at, ls, residual);
      _Forward(residual, coefficients, _AC_SCALE);
      var blockLevels = new int[16];
      for (var i = 0; i < 16; ++i)
        blockLevels[i] = _Quantise(coefficients[i], qAc, i == 0 ? 0.5 : 1.0 / 3);
      levels[b] = blockLevels;
      if (_AnyNonZero(blockLevels))
        cbp |= 1 << b;
    }

    for (var plane = 0; plane < 2; ++plane)
      for (var i = 0; i < 4; ++i) {
        var at = chromaAt + (i & 1) * 4 + (i & 2) * 2 * cs;
        var blockLevels = _ChromaLevels(plane == 0 ? source.Cb : source.Cr, plane == 0 ? recon.Cb : recon.Cr, at, cs, qcDc, qcAc);
        levels[16 + plane * 4 + i] = blockLevels;
        if (_AnyNonZero(blockLevels))
          cbp |= 1 << (16 + plane * 4 + i);
      }

    this._pendingRecon = (recon, lumaAt, chromaAt);
    return cbp;
  }

  private (Rv34Picture Recon, int LumaAt, int ChromaAt) _pendingRecon;

  private void _WriteInterResidual(Rv34BitWriter writer, int cbp, int[][] levels) {
    var (recon, lumaAt, chromaAt) = this._pendingRecon;
    var quant = this._quant;
    int qAc = Rv34Tables.QscaleTab[quant];
    int qcDc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[32 + quant]], qcAc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[quant]];
    var vlcs = Rv34VlcSet.Choose(quant, 0, true);
    _WriteCbp(writer, cbp, vlcs, 0);
    var ls = recon.LumaStride;
    for (var b = 0; b < 16; ++b)
      if ((cbp & (1 << b)) != 0)
        _WriteAndReconstruct(writer, levels[b], vlcs, 0, 0, recon.Luma, lumaAt + (b >> 2) * 4 * ls + (b & 3) * 4, ls, qAc, qAc);

    var chroma = new int[8][];
    Array.Copy(levels, 16, chroma, 0, 8);
    _WriteChroma(writer, recon, chromaAt, cbp >> 16, chroma, vlcs, 1, qcDc, qcAc);
  }

  internal static void CheckSize(int width, int height, bool rv30) {
    if (width <= 0 || height <= 0 || (width & 3) != 0 || (height & 3) != 0 || width > Rv34SliceHeader.MaxDimension || height > Rv34SliceHeader.MaxDimension)
      throw new NotSupportedException(
        $"This RealVideo {(rv30 ? 3 : 4)} encoder writes sizes that are multiples of four up to {Rv34SliceHeader.MaxDimension}; "
        + $"{width}x{height} was asked for.");
  }
}
