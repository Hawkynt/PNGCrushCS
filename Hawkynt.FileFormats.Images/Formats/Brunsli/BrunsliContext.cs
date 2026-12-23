using System;
using System.Numerics;

namespace FileFormat.Brunsli;

/// <summary>An adaptive binary probability with 8-bit precision, as the Brunsli coefficient coders keep it.</summary>
/// <remarks>Counts each outcome, rescaling by half once 254 have been seen, so recent data weighs more.</remarks>
internal struct BrunsliProbability {
  private const int _NORMALIZE_THRESHOLD = 254;
  private const int _INITIAL_TOTAL = 3;

  private byte _probability;
  private byte _total;
  private ushort _count;

  /// <summary>Chance that the next bit is zero, in 256ths.</summary>
  public readonly int Value => this._probability;

  public BrunsliProbability(int probability) {
    this._probability = (byte)probability;
    this._total = _INITIAL_TOTAL;
    this._count = (ushort)(_INITIAL_TOTAL * probability);
  }

  public void Add(int bit) {
    ++this._total;
    this._count += (ushort)(bit == 0 ? 256 : 1);
    this._probability = (byte)((this._count * (uint)BrunsliTables.Reciprocal17[this._total]) >> 17);
    if (this._total != _NORMALIZE_THRESHOLD)
      return;

    this._count >>= 1;
    this._total = _NORMALIZE_THRESHOLD >> 1;
  }

  public static BrunsliProbability[] Array(int length, int probability) {
    var result = new BrunsliProbability[length];
    result.AsSpan().Fill(new(probability));
    return result;
  }
}

/// <summary>The context modelling shared by the Brunsli encoder and decoder (google/brunsli <c>context.h</c>).</summary>
internal static class BrunsliContext {
  public const int MaxAverageContext = 8;
  public const int AverageContextCount = MaxAverageContext + 1;
  public const int NonzeroBits = 6;
  public const int NonzeroTreeSize = (1 << NonzeroBits) - 1;
  public const int NonzeroContextCount = NonzeroTreeSize / 2 + 1;
  public const int SchemeCount = 7;
  public const int EmptyBlockContextCount = 3;
  public const int DirectCodes = 8;
  public const int CoefficientAlphabetSize = DirectCodes + 10;
  private const int _AC_PREDICT_PRECISION = 1 << 13;

  // (int)(1.414213562 * 8192): the reference truncates its double constant to this.
  private const int _SQRT2_FIXED_POINT = 11585;

  public static int Log2Floor(uint value) => BitOperations.Log2(value);

  public static int ZeroDensityContext(int nonzerosLeft, int k, int scheme)
    => BrunsliTables.NonzeroCountContext[scheme * 64 + nonzerosLeft] + BrunsliTables.FrequencyContext[scheme * 64 + k];

  /// <summary>Context of a DC residual from the four neighbours already coded, read from a ring of one row.</summary>
  /// <param name="values">Absolute residuals with two fence entries before column 0.</param>
  /// <param name="x">Column; <paramref name="values"/>[x + 2] is the entry above it.</param>
  public static int WeightedAverageContextDc(int[] values, int x) {
    var sum = 1 + values[x] + values[x + 1] + values[x + 2] + values[x + 3];
    return (sum >> MaxAverageContext) != 0 ? MaxAverageContext : Log2Floor((uint)sum);
  }

  /// <summary>Weighted average of the magnitudes already coded at the same position around a block.</summary>
  /// <param name="values">The two-row ring of magnitudes, 64 to a block.</param>
  /// <param name="at">Index of the current position; one block back is the left neighbour.</param>
  /// <param name="previousRowDelta">Offset from the current row's entry to the one above.</param>
  public static int WeightedAverageContext(int[] values, int at, int previousRowDelta) {
    var sum = 4 + values[at] + (values[at - 64] + values[at + previousRowDelta]) * 2
              + values[at - 128] + values[at + previousRowDelta - 64] + values[at + previousRowDelta + 64];
    return (sum >> (MaxAverageContext + 2)) != 0 ? MaxAverageContext : Log2Floor((uint)sum) - 2;
  }

  public static void ComputeAcPredictMultipliers(ReadOnlySpan<int> quant, int[] multiplierRow, int[] multiplierColumn) {
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x) {
      multiplierRow[x + 8 * y] = quant[x + 8 * y] * _SQRT2_FIXED_POINT / quant[y * 8];
      // Transposed, so the row predictor walks it contiguously.
      multiplierColumn[x * 8 + y] = quant[x + 8 * y] * _SQRT2_FIXED_POINT / quant[x];
    }
  }

  private static (int Average, int Sign) _AcPredictContext(long prediction) {
    var multiplier = 1;
    if (prediction < 0) {
      multiplier = -1;
      prediction = -prediction;
    }

    var context = prediction >= 1 << MaxAverageContext ? MaxAverageContext : Log2Floor(2 * (uint)prediction + 1);
    return (context, MaxAverageContext + multiplier * context);
  }

  /// <summary>Predicts a coefficient of the first row from the block above (the "row" predictor).</summary>
  /// <param name="previous">Coefficients of the block above, read from <paramref name="previousAt"/>.</param>
  /// <param name="current">Coefficients of this block decoded so far, read from <paramref name="currentAt"/>.</param>
  /// <param name="multiplier">The column multipliers, read from <paramref name="multiplierAt"/>.</param>
  public static (int Average, int Sign) AcPredictContextRow(short[] previous, int previousAt, short[] current, int currentAt, int[] multiplier, int multiplierAt) {
    long delta = 0;
    for (var i = 1; i < 8; ++i) {
      var a = current[currentAt + 8 * i];
      var b = previous[previousAt + 8 * i];
      // The reference keeps each term in a 16-bit coefficient, so a sum that overflows wraps.
      var term = (short)((i & 1) != 0 ? a + b : a - b);
      delta += term * (long)multiplier[multiplierAt + i];
    }

    return _AcPredictContext(previous[previousAt] - delta / _AC_PREDICT_PRECISION);
  }

  /// <summary>Predicts a coefficient of the first column from the block to the left (the "column" predictor).</summary>
  public static (int Average, int Sign) AcPredictContextColumn(short[] previous, int previousAt, short[] current, int currentAt, int[] multiplier, int multiplierAt) {
    long delta = 0;
    for (var i = 1; i < 8; ++i) {
      var a = current[currentAt + i];
      var b = previous[previousAt + i];
      var term = (short)((i & 1) != 0 ? a + b : a - b);
      delta += term * (long)multiplier[multiplierAt + i];
    }

    return _AcPredictContext(previous[previousAt] - delta / _AC_PREDICT_PRECISION);
  }

  /// <summary>Context for the number of non-zeros of block x from its left and upper neighbours.</summary>
  /// <param name="previous">Counts of the row: entries before x are this row's, the rest the row above.</param>
  public static int NumNonzerosContext(byte[] previous, int x, int y) {
    int prediction;
    if (y == 0)
      prediction = x == 0 ? 0 : previous[x - 1];
    else if (x == 0)
      prediction = previous[x];
    else
      prediction = (previous[x - 1] + previous[x] + 1) / 2;

    return prediction / 2;
  }

  /// <summary>Number of non-empty blocks among the left and upper neighbours; outside the picture counts as non-empty.</summary>
  public static int IsEmptyBlockContext(int[] previousIsNonEmpty, int x) => previousIsNonEmpty[x] + previousIsNonEmpty[x + 1];

  /// <summary>Median-adaptive prediction of the DC coefficient of block (x, y) at <paramref name="at"/>.</summary>
  public static int PredictDc(short[] coefficients, int at, int x, int y, int stride) {
    if (y == 0)
      return x != 0 ? coefficients[at - 64] : 0;
    if (x == 0)
      return coefficients[at - stride];

    int w = coefficients[at - 64];
    int n = coefficients[at - stride];
    int nw = coefficients[at - stride - 64];
    var max = Math.Max(w, n);
    var min = w + n - max;
    if (nw > max)
      return min;
    if (nw < min)
      return max;

    return n + w - nw;
  }
}

/// <summary>Coding state of one component's DC residuals.</summary>
internal sealed class BrunsliDcState {
  public BrunsliProbability IsZero = new(135);
  public readonly BrunsliProbability[] IsEmptyBlock = BrunsliProbability.Array(BrunsliContext.EmptyBlockContextCount, 74);
  public readonly BrunsliProbability[] Sign = BrunsliProbability.Array(9, 128);
  public readonly BrunsliProbability[] FirstExtraBit = BrunsliProbability.Array(10, 150);

  /// <summary>One fence entry before column 0, so column x is at x + 1.</summary>
  public readonly int[] PreviousIsNonEmpty;

  /// <summary>Two fence entries before column 0 and one after, so column x is at x + 2.</summary>
  public readonly int[] PreviousAbsolute;

  /// <summary>One fence entry before column 0, so column x is at x + 1.</summary>
  public readonly int[] PreviousSign;

  public BrunsliDcState(int width) {
    this.PreviousIsNonEmpty = new int[width + 1];
    this.PreviousIsNonEmpty.AsSpan().Fill(1);
    this.PreviousAbsolute = new int[width + 3];
    this.PreviousSign = new int[width + 1];
  }
}

/// <summary>Coding state of one component's AC coefficients.</summary>
internal sealed class BrunsliAcState {
  public readonly int Width;
  public readonly int[] Order = new int[64];
  public readonly int[] MultiplierRow = new int[64];

  /// <summary>Transposed for the row predictor.</summary>
  public readonly int[] MultiplierColumn = new int[64];

  /// <summary>Eleven buckets of the non-zeros seen so far, by scan position.</summary>
  public readonly BrunsliProbability[] IsZero = new BrunsliProbability[11 * 64];
  public readonly BrunsliProbability[] Sign = new BrunsliProbability[(2 * BrunsliContext.MaxAverageContext + 1) * 64];
  public readonly BrunsliProbability[] NumNonzeros = new BrunsliProbability[BrunsliContext.NonzeroContextCount * BrunsliContext.NonzeroTreeSize];
  public readonly BrunsliProbability[] FirstExtraBit = BrunsliProbability.Array(10 * 64, 158);
  public readonly int[] PreviousIsNonEmpty;
  public readonly byte[] PreviousNumNonzeros;

  /// <summary>Two rows of magnitudes, 64 to a block, each row with two fence blocks before and one after.</summary>
  public readonly int[] PreviousAbsolute;

  /// <summary>Signs plus one of the row, 64 to a block, with one fence block before column 0.</summary>
  public readonly int[] PreviousSign;

  public BrunsliAcState(int width) {
    this.Width = width;
    for (var i = 0; i < 11; ++i)
    for (var k = 0; k < 64; ++k)
      this.IsZero[i * 64 + k] = new(BrunsliTables.InitialZeroProbability[k] + 9 * (i - 7));

    for (var i = 0; i < this.Sign.Length; ++i)
      this.Sign[i] = new(i < BrunsliContext.MaxAverageContext * 64 ? 108 : i < (BrunsliContext.MaxAverageContext + 1) * 64 ? 128 : 148);

    for (var i = 0; i < this.NumNonzeros.Length; ++i)
      this.NumNonzeros[i] = new(BrunsliTables.InitialNonzeroProbability[i]);

    this.PreviousIsNonEmpty = new int[width + 1];
    this.PreviousIsNonEmpty.AsSpan().Fill(1);
    this.PreviousNumNonzeros = new byte[width];
    this.PreviousAbsolute = new int[64 * 2 * (width + 3)];
    this.PreviousSign = new int[64 * (width + 1)];
  }
}
