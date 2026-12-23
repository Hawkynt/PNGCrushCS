using System;
using System.Runtime.CompilerServices;

namespace FileFormat.Lepton;

/// <summary>Eight 16-bit lanes, wrapping like the SIMD vectors the reference codes them with.</summary>
[InlineArray(8)]
internal struct LeptonLanes16 {
  private short _element;
}

/// <summary>Eight 32-bit lanes, wrapping like the SIMD vectors the reference codes them with.</summary>
[InlineArray(8)]
internal struct LeptonLanes32 {
  private int _element;
}

/// <summary>What a coded block leaves behind for its right and lower neighbours.</summary>
internal struct LeptonNeighborSummary {
  /// <summary>Predicted pixels just right of the block's right edge, one per row.</summary>
  public LeptonLanes16 EdgePixelsH;
  /// <summary>Predicted pixels just below the block's bottom edge, one per column.</summary>
  public LeptonLanes16 EdgePixelsV;
  /// <summary>Partial edge predictors for the block below, one per horizontal frequency.</summary>
  public LeptonLanes32 EdgeCoefsH;
  /// <summary>Partial edge predictors for the block to the right, one per vertical frequency.</summary>
  public LeptonLanes32 EdgeCoefsV;
  public byte NonZeros;
}

/// <summary>One component's quantisation table in the layouts the model needs.</summary>
internal sealed class LeptonQuantization {
  public readonly ushort[] Raster = new ushort[64];
  public readonly ushort[] Transposed = new ushort[64];

  /// <summary>Per edge coefficient: how many leading bits are coded with their own contexts.</summary>
  public readonly byte[] MinNoiseThreshold = new byte[14];

  public LeptonQuantization(ReadOnlySpan<ushort> zigzagTable) {
    for (var row = 0; row < 8; ++row)
      for (var column = 0; column < 8; ++column) {
        var q = zigzagTable[LeptonTables.RasterToZigzag[row * 8 + column]];
        this.Raster[row * 8 + column] = q;
        this.Transposed[column * 8 + row] = q;
      }

    for (var i = 0; i < 14; ++i) {
      var coordinate = i < 7 ? i + 1 : (i - 6) * 8;
      var q = this.Raster[coordinate];
      if (q >= 9)
        continue;

      var frequencyMax = (ushort)(LeptonTables.FrequencyMax[i] + q - 1);
      if (q != 0)
        frequencyMax = (ushort)(frequencyMax / q);

      var maxLength = LeptonTables.BitLength(frequencyMax);
      if (maxLength > LeptonTables.ResidualNoiseFloor)
        this.MinNoiseThreshold[i] = (byte)(maxLength - LeptonTables.ResidualNoiseFloor);
    }
  }
}

/// <summary>Which neighbours of a block have already been coded.</summary>
internal readonly record struct LeptonNeighborhood(bool Left, bool Above) {
  public bool All => this.Left && this.Above;

  public static readonly LeptonNeighborhood None = new(false, false);
  public static readonly LeptonNeighborhood LeftOnly = new(true, false);
  public static readonly LeptonNeighborhood AboveOnly = new(false, true);
  public static readonly LeptonNeighborhood Both = new(true, true);
}

/// <summary>The result of predicting a block's DC from its own AC and its neighbours' edges.</summary>
internal struct LeptonDcPrediction {
  public int PredictedDc;
  public short Uncertainty;
  public short Uncertainty2;
  public LeptonLanes16 NextEdgePixelsH;
  public LeptonLanes16 NextEdgePixelsV;
}

/// <summary>The predictors of the Lepton model, converted from lepton_jpeg_rust's <c>probability_tables.rs</c> and <c>idct.rs</c>.</summary>
/// <remarks>
/// The reference computes these with 8-lane SIMD types whose arithmetic wraps; every sum and product
/// here wraps the same way (C# integer arithmetic is unchecked), and the 16-bit lanes are narrowed
/// at exactly the points the reference narrows them, since the coded stream depends on it.
/// </remarks>
internal static class LeptonPredictor {

  /// <summary>Context bin from how many interior coefficients the coded neighbours had.</summary>
  public static int NonZeros7x7ContextBin(LeptonNeighborhood neighborhood, in LeptonNeighborSummary left, in LeptonNeighborSummary above) {
    var context = neighborhood switch {
      { Left: true, Above: true } => (above.NonZeros + left.NonZeros + 2) / 4,
      { Above: true } => (above.NonZeros + 1) / 2,
      { Left: true } => (left.NonZeros + 1) / 2,
      _ => 0,
    };
    return LeptonTables.NonZeroToBin[context];
  }

  /// <summary>Average magnitude of each coefficient across the coded neighbours, the prior for its size.</summary>
  public static void InteriorPriors(LeptonNeighborhood neighborhood, ReadOnlySpan<short> left, ReadOnlySpan<short> above, ReadOnlySpan<short> aboveLeft, Span<ushort> priors) {
    priors.Clear();
    if (neighborhood.All) {
      // Double weight for the sides against the corner, in 16 bits as the reference does.
      for (var i = 8; i < 64; ++i)
        priors[i] = (ushort)((ushort)((_Abs(left[i]) + _Abs(above[i])) * 13 + _Abs(aboveLeft[i]) * 6) >> 5);
    } else if (neighborhood.Left) {
      for (var i = 8; i < 64; ++i)
        priors[i] = _Abs(left[i]);
    } else if (neighborhood.Above) {
      for (var i = 8; i < 64; ++i)
        priors[i] = _Abs(above[i]);
    }
  }

  /// <summary>Edge predictors for the current block from its neighbours and its own interior.</summary>
  /// <remarks>
  /// Each edge coefficient is predicted so that the block's edge, after a 1-D IDCT along the edge
  /// normal, continues its neighbour's (arXiv:1704.06192, A.2.2). Only the interior of
  /// <paramref name="raster"/> contributes here: the basis weight of frequency zero is zero.
  /// </remarks>
  public static void PredictCurrentEdges(in LeptonNeighborSummary above, in LeptonNeighborSummary left, ReadOnlySpan<int> raster,
    out LeptonLanes32 horizontal, out LeptonLanes32 vertical) {
    horizontal = above.EdgeCoefsH;
    vertical = left.EdgeCoefsV;
    var basis = LeptonTables.IcosBased8192Scaled;
    for (var column = 1; column < 8; ++column) {
      var sum = 0;
      for (var row = 0; row < 8; ++row) {
        var value = raster[column * 8 + row];
        vertical[row] -= value * basis[column];
        sum += value * basis[row];
      }

      horizontal[column] -= sum;
    }
  }

  /// <summary>The block's own contribution to the edge predictors of the blocks right of and below it.</summary>
  public static void PredictNextEdges(ReadOnlySpan<int> raster, out LeptonLanes32 horizontal, out LeptonLanes32 vertical) {
    horizontal = default;
    vertical = default;
    var basis = LeptonTables.IcosBased8192ScaledPm;
    for (var row = 0; row < 8; ++row)
      vertical[row] = basis[0] * raster[row];

    for (var column = 1; column < 8; ++column) {
      var sum = 0;
      for (var row = 0; row < 8; ++row) {
        var value = raster[column * 8 + row];
        sum += basis[row] * value;
        vertical[row] += basis[column] * value;
      }

      horizontal[column] = sum;
    }
  }

  /// <summary>The prior for one edge coefficient: its predictor over its dequantisation step.</summary>
  public static int EdgePrior(LeptonNeighborhood neighborhood, bool horizontal, LeptonQuantization quantization, int coordinate, in LeptonLanes32 predictors) {
    if (horizontal ? !neighborhood.Above : !neighborhood.Left)
      return 0;

    var prediction = predictors[horizontal ? coordinate >> 3 : coordinate];
    var divisor = quantization.Transposed[coordinate] << 13;
    if (divisor == 0)
      throw new System.IO.InvalidDataException("Lepton edge prediction meets a zero quantisation step.");

    return prediction / divisor;
  }

  /// <summary>Predicts the DC from the pixels the AC alone produces and the neighbours' edges.</summary>
  public static LeptonDcPrediction PredictDc(LeptonNeighborhood neighborhood, ReadOnlySpan<int> raster, int q0,
    in LeptonNeighborSummary left, in LeptonNeighborSummary above, bool sixteenBitPredict, bool sixteenBitEstimate) {
    Span<short> pixels = stackalloc short[64];
    InverseDct(raster, pixels);

    LeptonLanes16 verticalPrediction = default, horizontalPrediction = default;
    var result = new LeptonDcPrediction();
    for (var i = 0; i < 8; ++i) {
      verticalPrediction[i] = _Extrapolate(pixels[i], pixels[8 + i], sixteenBitPredict);
      horizontalPrediction[i] = _Extrapolate(pixels[i * 8], pixels[i * 8 + 1], sixteenBitPredict);
      result.NextEdgePixelsV[i] = _Extrapolate(pixels[56 + i], pixels[48 + i], sixteenBitEstimate);
      result.NextEdgePixelsH[i] = _Extrapolate(pixels[i * 8 + 7], pixels[i * 8 + 6], sixteenBitEstimate);
    }

    if (!neighborhood.Left && !neighborhood.Above)
      return result;

    int min = short.MaxValue, max = short.MinValue, sumHorizontal = 0, sumVertical = 0;
    for (var i = 0; i < 8; ++i) {
      if (neighborhood.Left) {
        var delta = (short)(left.EdgePixelsH[i] - horizontalPrediction[i]);
        min = Math.Min(min, delta);
        max = Math.Max(max, delta);
        sumHorizontal += delta;
      }

      if (neighborhood.Above) {
        var delta = (short)(above.EdgePixelsV[i] - verticalPrediction[i]);
        min = Math.Min(min, delta);
        max = Math.Max(max, delta);
        sumVertical += delta;
      }
    }

    if (!neighborhood.Left)
      sumHorizontal = sumVertical;
    else if (!neighborhood.Above)
      sumVertical = sumHorizontal;

    var average = (sumVertical + sumHorizontal) >> 1;
    sumHorizontal -= average;
    sumVertical -= average;
    var farAfield = Math.Abs(sumHorizontal) < Math.Abs(sumVertical) ? sumHorizontal : sumVertical;
    result.Uncertainty = (short)((max - min) >> 3);
    result.Uncertainty2 = (short)(farAfield >> 3);
    result.PredictedDc = (average / q0 + 4) >> 3;
    return result;
  }

  /// <summary>Folds a coded DC residual back into range around its prediction, or the reverse.</summary>
  public static int PredictOrUnpredictDc(short value, bool recover, int predicted) {
    const int maxValue = 1 << (LeptonTables.MaxExponent - 1);
    var result = value + (recover ? predicted : -predicted);
    if (result < -maxValue)
      result += 2 * maxValue + 1;
    if (result > maxValue)
      result -= 2 * maxValue + 1;
    return result;
  }

  public static LeptonNeighborSummary Summarize(in LeptonDcPrediction prediction, int dequantizedDc, byte nonZeros,
    in LeptonLanes32 horizontal, in LeptonLanes32 vertical) {
    var summary = new LeptonNeighborSummary {
      EdgeCoefsH = horizontal,
      EdgeCoefsV = vertical,
      NonZeros = nonZeros,
    };
    var dc = (short)dequantizedDc;
    for (var i = 0; i < 8; ++i) {
      summary.EdgePixelsH[i] = (short)(prediction.NextEdgePixelsH[i] + dc);
      summary.EdgePixelsV[i] = (short)(prediction.NextEdgePixelsV[i] + dc);
    }

    return summary;
  }

  /// <summary>The integer 8x8 IDCT the model predicts with, from a transposed dequantised block.</summary>
  /// <remarks>
  /// Converted from lepton_jpeg_rust <c>run_idct</c>, itself the classic Chen–Wang integer IDCT
  /// with 11-bit constants. Output is row-major pixels (<c>y * 8 + x</c>), without level shift.
  /// </remarks>
  public static void InverseDct(ReadOnlySpan<int> raster, Span<short> pixels) {
    const int w1 = 2841, w2 = 2676, w3 = 2408, w5 = 1609, w6 = 1108, w7 = 565;
    const int r2 = 181;
    Span<int> intermediate = stackalloc int[64];

    // Horizontal pass: one row (vertical frequency) at a time across the horizontal frequencies.
    for (var lane = 0; lane < 8; ++lane) {
      var x0 = (raster[lane] << 11) + 128;
      var x1 = raster[8 + lane];
      var x2 = raster[16 + lane];
      var x3 = raster[24 + lane];
      var x4 = raster[32 + lane] << 11;
      var x5 = raster[40 + lane];
      var x6 = raster[48 + lane];
      var x7 = raster[56 + lane];

      var x8 = w7 * (x1 + x7);
      x1 = x8 + (w1 - w7) * x1;
      x7 = x8 - (w1 + w7) * x7;
      x8 = w3 * (x5 + x3);
      x5 = x8 - (w3 - w5) * x5;
      x3 = x8 - (w3 + w5) * x3;

      x8 = x0 + x4;
      x0 -= x4;
      x4 = w6 * (x2 + x6);
      x6 = x4 - (w2 + w6) * x6;
      x2 = x4 + (w2 - w6) * x2;
      x4 = x1 + x5;
      x1 -= x5;
      x5 = x7 + x3;
      x7 -= x3;

      x3 = x8 + x2;
      x8 -= x2;
      x2 = x0 + x6;
      x0 -= x6;
      x6 = (r2 * (x1 + x7) + 128) >> 8;
      x1 = (r2 * (x1 - x7) + 128) >> 8;

      // Stored by output column, lane being the vertical frequency.
      intermediate[0 * 8 + lane] = (x3 + x4) >> 8;
      intermediate[1 * 8 + lane] = (x2 + x6) >> 8;
      intermediate[2 * 8 + lane] = (x0 + x1) >> 8;
      intermediate[3 * 8 + lane] = (x8 + x5) >> 8;
      intermediate[4 * 8 + lane] = (x8 - x5) >> 8;
      intermediate[5 * 8 + lane] = (x0 - x1) >> 8;
      intermediate[6 * 8 + lane] = (x2 - x6) >> 8;
      intermediate[7 * 8 + lane] = (x3 - x4) >> 8;
    }

    // Vertical pass: one output column at a time across the vertical frequencies.
    for (var column = 0; column < 8; ++column) {
      var source = intermediate.Slice(column * 8, 8);
      var y0 = (source[0] << 8) + 8192;
      var y1 = source[1];
      var y2 = source[2];
      var y3 = source[3];
      var y4 = source[4] << 8;
      var y5 = source[5];
      var y6 = source[6];
      var y7 = source[7];

      var y8 = w7 * (y1 + y7) + 4;
      y1 = (y8 + (w1 - w7) * y1) >> 3;
      y7 = (y8 - (w1 + w7) * y7) >> 3;
      y8 = w3 * (y5 + y3) + 4;
      y5 = (y8 - (w3 - w5) * y5) >> 3;
      y3 = (y8 - (w3 + w5) * y3) >> 3;

      y8 = y0 + y4;
      y0 -= y4;
      y4 = w6 * (y2 + y6) + 4;
      y6 = (y4 - (w2 + w6) * y6) >> 3;
      y2 = (y4 + (w2 - w6) * y2) >> 3;
      y4 = y1 + y5;
      y1 -= y5;
      y5 = y7 + y3;
      y7 -= y3;

      y3 = y8 + y2;
      y8 -= y2;
      y2 = y0 + y6;
      y0 -= y6;
      y6 = (r2 * (y1 + y7) + 128) >> 8;
      y1 = (r2 * (y1 - y7) + 128) >> 8;

      pixels[0 * 8 + column] = (short)((y3 + y4) >> 11);
      pixels[1 * 8 + column] = (short)((y2 + y6) >> 11);
      pixels[2 * 8 + column] = (short)((y0 + y1) >> 11);
      pixels[3 * 8 + column] = (short)((y8 + y5) >> 11);
      pixels[4 * 8 + column] = (short)((y8 - y5) >> 11);
      pixels[5 * 8 + column] = (short)((y0 - y1) >> 11);
      pixels[6 * 8 + column] = (short)((y2 - y6) >> 11);
      pixels[7 * 8 + column] = (short)((y3 - y4) >> 11);
    }
  }

  /// <summary>Continues the line through <paramref name="a1"/> and <paramref name="a2"/> half a pixel past <paramref name="a1"/>.</summary>
  private static short _Extrapolate(short a1, short a2, bool sixteenBit) {
    if (sixteenBit) {
      var delta = (short)(a1 - a2);
      var half = (short)((short)(delta - (delta >> 15)) >> 1);
      return (short)(a1 + half);
    }

    var wide = a1 - a2;
    return (short)(a1 + ((wide - (wide >> 31)) >> 1));
  }

  private static ushort _Abs(short value) => (ushort)(value < 0 ? -value : value);
}
