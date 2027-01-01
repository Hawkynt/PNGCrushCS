using System;
using System.Numerics;

namespace FileFormat.Avif.Codec;

/// <summary>An affine motion model split into the two shears of AV1 7.11.3.6.</summary>
internal readonly struct Av1WarpedMotion {

  private const int _PREC_BITS = Av1Constants.WarpedModelPrecBits;
  private const int _DIV_LUT_BITS = 8;
  private const int _DIV_LUT_PREC_BITS = 14;
  private const int _PARAM_REDUCE_BITS = 6;
  private const int _LS_MV_MAX = 256;
  private const int _TRANS_CLAMP = 1 << 23;
  private const int _NONDIAG_CLAMP = 1 << 13;

  private readonly int _p0;
  private readonly int _p1;
  private readonly int _p2;
  private readonly int _p3;
  private readonly int _p4;
  private readonly int _p5;
  private readonly int _alpha;
  private readonly int _beta;
  private readonly int _gamma;
  private readonly int _delta;

  /// <param name="model">The six parameters in the order of gm_params.</param>
  public Av1WarpedMotion(ReadOnlySpan<int> model) {
    (this._p0, this._p1, this._p2, this._p3, this._p4, this._p5) = (model[0], model[1], model[2], model[3], model[4], model[5]);
    if (this._p2 <= 0)
      return;

    var (shift, factor) = _ResolveDivisor(this._p2);
    var gamma = RoundSigned(((long)this._p4 << _PREC_BITS) * factor, shift);
    var delta = this._p5 - RoundSigned((long)this._p3 * this._p4 * factor, shift) - (1 << _PREC_BITS);
    this._alpha = _Reduce(this._p2 - (1 << _PREC_BITS));
    this._beta = _Reduce(this._p3);
    this._gamma = _Reduce(gamma);
    this._delta = _Reduce(delta);
    this.IsValid = 4 * Math.Abs(this._alpha) + 7 * Math.Abs(this._beta) < 1 << _PREC_BITS
      && 4 * Math.Abs(this._gamma) + 4 * Math.Abs(this._delta) < 1 << _PREC_BITS;
  }

  /// <summary>Whether the shears stay small enough for the filters.</summary>
  public bool IsValid { get; }

  /// <summary>Round2Signed() of AV1 4.7.</summary>
  public static long RoundSigned(long value, int bits) {
    if (bits == 0)
      return value;
    var half = 1L << (bits - 1);
    return value >= 0 ? (value + half) >> bits : -((-value + half) >> bits);
  }

  private static int _Reduce(long value) =>
    (int)RoundSigned(Math.Clamp(value, short.MinValue, short.MaxValue), _PARAM_REDUCE_BITS) << _PARAM_REDUCE_BITS;

  /// <summary>AV1 7.11.3.7: a factor and a shift that stand in for a division.</summary>
  private static (int Shift, int Factor) _ResolveDivisor(long divisor) {
    var absolute = Math.Abs(divisor);
    var n = 63 - BitOperations.LeadingZeroCount((ulong)absolute);
    var e = absolute - (1L << n);
    var f = n > _DIV_LUT_BITS ? RoundSigned(e, n - _DIV_LUT_BITS) : e << (_DIV_LUT_BITS - n);
    int factor = Av1InterTables.DivLut[(int)f];
    return (n + _DIV_LUT_PREC_BITS, divisor < 0 ? -factor : factor);
  }

  /// <summary>
  /// AV1 7.11.3.8: fits a model to the motion of neighbouring blocks by least squares.
  /// </summary>
  /// <param name="samples">Four values per sample: source row and column, destination row and column.</param>
  /// <param name="midY">Row of the middle of the block.</param>
  /// <param name="midX">Column of the middle of the block.</param>
  /// <param name="mv">The vector of the block itself.</param>
  /// <param name="result">The model.</param>
  public static bool TryEstimate(
    ReadOnlySpan<int> samples, int midY, int midX, Av1MotionVector mv, out Av1WarpedMotion result
  ) {
    static long Product(int a, int b) => (a * b >> 2) + (a + b);

    long a00 = 0, a01 = 0, a11 = 0, bx0 = 0, bx1 = 0, by0 = 0, by1 = 0;
    for (; samples.Length >= 4; samples = samples[4..]) {
      var sy = samples[0] - midY * 8;
      var sx = samples[1] - midX * 8;
      var dy = samples[2] - midY * 8 - mv.Row;
      var dx = samples[3] - midX * 8 - mv.Col;
      if (Math.Abs(sx - dx) >= _LS_MV_MAX || Math.Abs(sy - dy) >= _LS_MV_MAX)
        continue;

      a00 += Product(sx, sx) + 8;
      a01 += Product(sx, sy) + 4;
      a11 += Product(sy, sy) + 8;
      bx0 += Product(sx, dx) + 8;
      bx1 += Product(sy, dx) + 4;
      by0 += Product(sx, dy) + 4;
      by1 += Product(sy, dy) + 8;
    }

    result = default;
    var determinant = a00 * a11 - a01 * a01;
    if (determinant == 0)
      return false;

    var (shift, resolved) = _ResolveDivisor(determinant);
    long factor = resolved;
    shift -= _PREC_BITS;
    if (shift < 0) {
      factor <<= -shift;
      shift = 0;
    }

    int Divide(long value, int middle) =>
      (int)Math.Clamp(RoundSigned(value * factor, shift), middle - _NONDIAG_CLAMP + 1, middle + _NONDIAG_CLAMP - 1);

    const int ONE = 1 << _PREC_BITS;
    Span<int> model = stackalloc int[6];
    model[2] = Divide(a11 * bx0 - a01 * bx1, ONE);
    model[3] = Divide(-a01 * bx0 + a00 * bx1, 0);
    model[4] = Divide(a11 * by0 - a01 * by1, 0);
    model[5] = Divide(-a01 * by0 + a00 * by1, ONE);
    var vx = ((long)mv.Col << (_PREC_BITS - 3)) - ((long)midX * (model[2] - ONE) + (long)midY * model[3]);
    var vy = ((long)mv.Row << (_PREC_BITS - 3)) - ((long)midX * model[4] + (long)midY * (model[5] - ONE));
    model[0] = (int)Math.Clamp(vx, -_TRANS_CLAMP, _TRANS_CLAMP - 1);
    model[1] = (int)Math.Clamp(vy, -_TRANS_CLAMP, _TRANS_CLAMP - 1);
    result = new(model);
    return result.IsValid;
  }

  /// <summary>AV1 7.11.3.5 for a whole block, whose sides are multiples of eight samples.</summary>
  public void Predict(
    in Av1ReferencePlane reference, int x, int y, int width, int height, int subX, int subY,
    int round0, int round1, int[] target
  ) {
    Span<int> intermediate = stackalloc int[15 * 8];
    for (var blockY = 0; blockY < height; blockY += 8)
      for (var blockX = 0; blockX < width; blockX += 8) {
        long sourceX = (x + blockX + 4) << subX;
        long sourceY = (y + blockY + 4) << subY;
        var x4 = (this._p2 * sourceX + this._p3 * sourceY + this._p0) >> subX;
        var y4 = (this._p4 * sourceX + this._p5 * sourceY + this._p1) >> subY;
        var ix4 = (int)(x4 >> _PREC_BITS);
        var iy4 = (int)(y4 >> _PREC_BITS);
        var sx4 = (int)(x4 & ((1 << _PREC_BITS) - 1));
        var sy4 = (int)(y4 & ((1 << _PREC_BITS) - 1));
        this._WarpRows(reference, ix4, iy4, sx4, round0, intermediate);
        this._WarpColumns(intermediate, sy4, round1, target.AsSpan(blockY * Av1InterPrediction.Stride + blockX));
      }
  }

  private void _WarpRows(in Av1ReferencePlane reference, int ix4, int iy4, int sx4, int round0, Span<int> intermediate) {
    for (var i1 = -7; i1 < 8; ++i1) {
      var row = reference.Samples.AsSpan(
        Math.Clamp(iy4 + i1, 0, reference.LastY) * reference.Stride, reference.LastX + 1);
      var isInside = ix4 >= 7 && ix4 + 7 < row.Length;
      for (var i2 = -4; i2 < 4; ++i2) {
        var filter = _GetFilter(sx4 + this._alpha * i2 + this._beta * i1);
        var sum = 1 << (round0 - 1);
        var first = ix4 + i2 - 3;
        if (isInside) {
          var source = row.Slice(first, 8);
          for (var i3 = 0; i3 < 8; ++i3)
            sum += filter[i3] * source[i3];
        } else
          for (var i3 = 0; i3 < 8; ++i3)
            sum += filter[i3] * row[Math.Clamp(first + i3, 0, reference.LastX)];
        intermediate[(i1 + 7) * 8 + i2 + 4] = sum >> round0;
      }
    }
  }

  private void _WarpColumns(ReadOnlySpan<int> intermediate, int sy4, int round1, Span<int> target) {
    for (var i1 = -4; i1 < 4; ++i1)
      for (var i2 = -4; i2 < 4; ++i2) {
        var filter = _GetFilter(sy4 + this._gamma * i2 + this._delta * i1);
        var sum = 1 << (round1 - 1);
        for (var i3 = 0; i3 < 8; ++i3)
          sum += filter[i3] * intermediate[(i1 + i3 + 4) * 8 + i2 + 4];
        target[(i1 + 4) * Av1InterPrediction.Stride + i2 + 4] = sum >> round1;
      }
  }

  private static ReadOnlySpan<sbyte> _GetFilter(int position) =>
    Av1InterTables.WarpedFilters.AsSpan((((position + (1 << 9)) >> 10) + 64) * 8, 8);
}
