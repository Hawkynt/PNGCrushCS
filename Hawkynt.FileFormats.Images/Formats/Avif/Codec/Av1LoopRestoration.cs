using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FileFormat.Avif.Codec;

/// <summary>
/// Per-restoration-unit parameters read from the tile data (AV1 5.11.57 read_lr_unit).
/// </summary>
/// <remarks>
/// The tile decoder writes one unit at a time: every array is a flat per-plane buffer sized for
/// <c>UnitRows[plane] * UnitCols[plane]</c> units and addressed by
/// <c>unitRow * UnitCols[plane] + unitCol</c>. The unit counts differ
/// between luma and chroma, which is why they are stored per plane rather than derived once.
/// </remarks>
internal sealed class Av1LoopRestorationUnits {

  /// <summary>Allocates empty (RESTORE_NONE) unit grids for every plane.</summary>
  /// <param name="header">The header with the unit sizes and the width after super-resolution.</param>
  /// <param name="picture">The frame the units belong to.</param>
  public Av1LoopRestorationUnits(Av1FrameHeader header, Av1DecodedFrame picture) {
    var planes = picture.NumPlanes;
    this.UnitCols = new int[planes];
    this.UnitRows = new int[planes];
    this.Types = new byte[planes][];
    this.WienerVertical = new short[planes][];
    this.WienerHorizontal = new short[planes][];
    this.SgrSet = new byte[planes][];
    this.SgrXqd = new short[planes][];

    for (var plane = 0; plane < planes; ++plane) {
      if (header.LrType[plane] == Av1RestorationType.None)
        continue;

      var unitSize = header.LoopRestorationSize[plane];
      var cols = _CountUnits(unitSize, (header.UpscaledWidth + picture.SubX[plane]) >> picture.SubX[plane]);
      var rows = _CountUnits(unitSize, picture.Heights[plane]);
      this.UnitCols[plane] = cols;
      this.UnitRows[plane] = rows;

      var count = cols * rows;
      this.Types[plane] = new byte[count];
      this.WienerVertical[plane] = new short[count * Av1Constants.WienerCoeffs];
      this.WienerHorizontal[plane] = new short[count * Av1Constants.WienerCoeffs];
      this.SgrSet[plane] = new byte[count];
      this.SgrXqd[plane] = new short[count * 2];
    }
  }

  /// <summary>AV1 5.11.57 count_units_in_frame().</summary>
  private static int _CountUnits(int unitSize, int size) => Math.Max((size + (unitSize >> 1)) / unitSize, 1);

  /// <summary>Restoration units across the frame, per plane.</summary>
  public int[] UnitCols { get; }

  /// <summary>Restoration units down the frame, per plane.</summary>
  public int[] UnitRows { get; }

  /// <summary>Restoration type of each unit as an <see cref="Av1RestorationType"/>; only None,
  /// Wiener and SgrProj occur per unit, Switchable is a frame level choice.</summary>
  public byte[][] Types { get; }

  /// <summary>The three coded vertical Wiener taps of each unit, three entries per unit.</summary>
  public short[][] WienerVertical { get; }

  /// <summary>The three coded horizontal Wiener taps of each unit, three entries per unit.</summary>
  public short[][] WienerHorizontal { get; }

  /// <summary><c>lr_sgr_set</c> of each unit, the index into Sgr_Params.</summary>
  public byte[][] SgrSet { get; }

  /// <summary><c>lr_sgr_xqd</c> of each unit, two entries per unit.</summary>
  public short[][] SgrXqd { get; }
}

/// <summary>
/// AV1 loop restoration (specification 7.17), ported from libaom's
/// <c>av1_loop_restoration_filter_frame</c>, <c>wiener_filter_stripe</c> and
/// <c>av1_selfguided_restoration_c</c> in <c>av1/common/restoration.c</c>.
/// </summary>
/// <remarks>
/// The specification filters 4x4 blocks and selects the source of each fetched sample. Here the part of
/// a restoration unit inside one stripe is gathered with its surroundings first and filtered as a whole.
/// </remarks>
internal static class Av1LoopRestoration {

  private const int _FilterBits = 7;
  private const int _SgrRstBits = 4;
  private const int _SgrPrjBits = Av1Constants.SgrProjPrecBits;
  private const int _SgrBits = 8;
  private const int _SgrMTableBits = 20;
  private const int _SgrRecipBits = 12;

  /// <summary>Samples the filters read on each side of what they restore.</summary>
  private const int _Border = 3;
  private const int _StripeHeight = 64;

  /// <summary>A unit covers up to one and a half times the largest unit size.</summary>
  private const int _MaxWidth = 384;
  private const int _Stride = _MaxWidth + 2 * _Border + 10;
  private const int _Rows = _StripeHeight + 2 * _Border;

  /// <summary>AV1 7.17: restores the frame in place.</summary>
  /// <param name="frame">The output of CDEF after super-resolution.</param>
  /// <param name="deblocked">The frame before CDEF, after the same super-resolution.</param>
  /// <param name="fh">Frame header carrying the frame level restoration type and unit size.</param>
  /// <param name="units">Per-unit parameters parsed from the tile data.</param>
  public static void Apply(
    Av1DecodedFrame frame, Av1DecodedFrame deblocked, Av1FrameHeader fh, Av1LoopRestorationUnits units) {
    var work = new _Work();
    for (var plane = 0; plane < frame.NumPlanes; ++plane)
      if (fh.LrType[plane] != Av1RestorationType.None)
        _RestorePlane(frame, (short[])frame.Planes[plane].Clone(), deblocked, fh, units, plane, work);
  }

  private static void _RestorePlane(
    Av1DecodedFrame frame, short[] cdef, Av1DecodedFrame deblocked, Av1FrameHeader fh,
    Av1LoopRestorationUnits units, int plane, _Work work) {
    var subY = frame.SubY[plane];
    var width = frame.Widths[plane];
    var height = frame.Heights[plane];
    var unitSize = fh.LoopRestorationSize[plane];
    var unitCols = units.UnitCols[plane];
    var unitRows = units.UnitRows[plane];
    var stride = frame.Strides[plane];

    // Stripes are 64 luma samples high but offset upwards by 8, so a superblock row produces exactly
    // the deblocked rows the next stripe needs.
    for (var y = 0; y < height;) {
      var stripe = ((y << subY) + 8) / _StripeHeight;
      var start = (-8 + stripe * _StripeHeight) >> subY;
      var end = start + (_StripeHeight >> subY);
      var bottom = Math.Min(end, height);
      var unitRow = Math.Min(unitRows - 1, (y + (8 >> subY)) / unitSize);
      for (var unitCol = 0; unitCol < unitCols; ++unitCol) {
        var unit = unitRow * unitCols + unitCol;
        var type = (Av1RestorationType)units.Types[plane][unit];
        if (type == Av1RestorationType.None)
          continue;

        var x = unitCol * unitSize;
        var w = (unitCol == unitCols - 1 ? width : x + unitSize) - x;
        var h = bottom - y;
        for (var row = -_Border; row < h + _Border; ++row) {
          // A fetch never goes more than two rows past the stripe, so that no extra line buffers are
          // needed.
          var sourceY = Math.Clamp(y + row, 0, height - 1);
          var source = cdef;
          if (sourceY < start) {
            source = deblocked.Planes[plane];
            sourceY = Math.Max(start - 2, sourceY);
          } else if (sourceY >= end) {
            source = deblocked.Planes[plane];
            sourceY = Math.Min(end + 1, sourceY);
          }

          var line = source.AsSpan(sourceY * stride, width);
          var target = work.Source.AsSpan((row + _Border) * _Stride, _Stride);
          for (var column = -_Border; column < 0; ++column)
            target[column + _Border] = line[Math.Max(0, x + column)];
          var inside = Math.Min(w + _Border, width - x);
          var samples = line.Slice(x, inside);
          for (var column = 0; column < samples.Length; ++column)
            target[column + _Border] = samples[column];
          for (var column = inside; column < w + _Border; ++column)
            target[column + _Border] = line[width - 1];
        }

        var output = frame.Planes[plane].AsSpan(y * stride + x);
        if (type == Av1RestorationType.Wiener)
          _WienerFilter(work, output, stride, units, plane, unit, w, h, frame.BitDepth);
        else
          _SelfGuidedFilter(work, output, stride, units, plane, unit, w, h, frame.BitDepth);
      }

      y = bottom;
    }
  }

  /// <summary>The buffers of the filters, all with the row length <see cref="_Stride"/>.</summary>
  private sealed class _Work {
    public readonly int[] Source = new int[_Stride * _Rows];
    public readonly int[] Rows = new int[_Stride * _Rows];
    public readonly int[] ColumnSums = new int[_Stride];
    public readonly int[] ColumnSquares = new int[_Stride];
    public readonly int[] A = new int[_Stride * _Rows];
    public readonly int[] B = new int[_Stride * _Rows];
    public readonly int[][] Filtered = [new int[_Stride * _Rows], new int[_Stride * _Rows]];
  }

  /// <summary>AV1 7.17.4 Wiener filter process: a separable symmetric 7 tap convolution with unit
  /// DC gain.</summary>
  private static void _WienerFilter(
    _Work work, Span<short> output, int stride, Av1LoopRestorationUnits units, int plane, int unit,
    int w, int h, int bitDepth) {
    Span<int> filter = stackalloc int[4];

    // Rounding variables (AV1 7.11.3.2 with isCompound 0), chosen so the horizontal result fits in
    // 16 bits at every bit depth.
    var round0 = bitDepth == 12 ? 5 : 3;
    var round1 = bitDepth == 12 ? 9 : 11;
    var offset = 1 << (bitDepth + _FilterBits - round0 - 1);
    var limit = (1 << (bitDepth + 1 + _FilterBits - round0)) - 1;

    // The coded coefficients arrive vertical first but are applied horizontal first.
    _WienerCoefficients(units.WienerHorizontal[plane], unit * Av1Constants.WienerCoeffs, filter);
    for (var y = 0; y < h + 2 * _Border; ++y)
      _Convolve(
        work.Source.AsSpan(y * _Stride), 1, work.Rows.AsSpan(y * _Stride, w), filter, round0, -offset, limit - offset);

    _WienerCoefficients(units.WienerVertical[plane], unit * Av1Constants.WienerCoeffs, filter);
    var line = work.ColumnSums.AsSpan(0, w);
    for (var y = 0; y < h; ++y) {
      _Convolve(work.Rows.AsSpan(y * _Stride), _Stride, line, filter, round1, 0, (1 << bitDepth) - 1);
      var target = output.Slice(y * stride, w);
      for (var x = 0; x < target.Length; ++x)
        target[x] = (short)line[x];
    }
  }

  /// <summary>Applies the seven taps <paramref name="step"/> samples apart, rounds and clips.</summary>
  private static void _Convolve(
    ReadOnlySpan<int> source, int step, Span<int> target, ReadOnlySpan<int> filter, int round, int min, int max) {
    var rounding = 1 << (round - 1);
    var x = 0;
    ref var s = ref MemoryMarshal.GetReference(source);
    ref var t = ref MemoryMarshal.GetReference(target);
    _ = source[6 * step + target.Length - 1];
    var (f0, f1, f2, f3) = (new Vector<int>(filter[0]), new Vector<int>(filter[1]), new Vector<int>(filter[2]), new Vector<int>(filter[3]));
    var (vRounding, vMin, vMax) = (new Vector<int>(rounding), new Vector<int>(min), new Vector<int>(max));
    for (; x <= target.Length - Vector<int>.Count; x += Vector<int>.Count) {
      var sum = f0 * (Vector.LoadUnsafe(ref s, (nuint)x) + Vector.LoadUnsafe(ref s, (nuint)(x + 6 * step)))
        + f1 * (Vector.LoadUnsafe(ref s, (nuint)(x + step)) + Vector.LoadUnsafe(ref s, (nuint)(x + 5 * step)))
        + f2 * (Vector.LoadUnsafe(ref s, (nuint)(x + 2 * step)) + Vector.LoadUnsafe(ref s, (nuint)(x + 4 * step)))
        + f3 * Vector.LoadUnsafe(ref s, (nuint)(x + 3 * step))
        + vRounding;
      Vector.Min(vMax, Vector.Max(vMin, sum >> round)).StoreUnsafe(ref t, (nuint)x);
    }

    for (; x < target.Length; ++x) {
      var sum = filter[0] * (source[x] + source[x + 6 * step])
        + filter[1] * (source[x + step] + source[x + 5 * step])
        + filter[2] * (source[x + 2 * step] + source[x + 4 * step])
        + filter[3] * source[x + 3 * step];
      target[x] = Math.Clamp((sum + rounding) >> round, min, max);
    }
  }

  /// <summary>AV1 7.17.5 Wiener coefficient process: the filter is symmetric with unit DC gain, so
  /// only three of the seven taps are coded.</summary>
  private static void _WienerCoefficients(short[] coeffs, int offset, Span<int> filter) {
    filter[3] = 128;
    for (var i = 0; i < Av1Constants.WienerCoeffs; ++i) {
      filter[i] = coeffs[offset + i];
      filter[3] -= 2 * filter[i];
    }
  }

  /// <summary>AV1 7.17.2 self guided filter process: blends the sample with two box filtered
  /// versions of its neighbourhood using the coded projection weights.</summary>
  private static void _SelfGuidedFilter(
    _Work work, Span<short> output, int stride, Av1LoopRestorationUnits units, int plane, int unit,
    int w, int h, int bitDepth) {
    var set = units.SgrSet[plane][unit];
    int w0 = units.SgrXqd[plane][unit * 2];
    int w1 = units.SgrXqd[plane][unit * 2 + 1];
    var w2 = (1 << _SgrPrjBits) - w0 - w1;

    // Sgr_Params is stored in libaom's layout: r0, r1, then the two precomputed 1/(n*n*eps) scales
    // that the specification derives from the coded eps values (see _BoxFilter).
    var r0 = Av1PostFilterTables.SgrParams[set * 4];
    var r1 = Av1PostFilterTables.SgrParams[set * 4 + 1];
    if (r0 != 0)
      _BoxFilter(work, w, h, set, 0, bitDepth);
    if (r1 != 0)
      _BoxFilter(work, w, h, set, 1, bitDepth);

    var maxSample = (1 << bitDepth) - 1;
    for (var y = 0; y < h; ++y) {
      var target = output.Slice(y * stride, w);
      var source = work.Source.AsSpan((y + _Border) * _Stride + _Border, w);
      var flt0 = work.Filtered[0].AsSpan(y * _Stride, w);
      var flt1 = work.Filtered[1].AsSpan(y * _Stride, w);
      for (var x = 0; x < target.Length; ++x) {
        var u = source[x] << _SgrRstBits;
        var v = w1 * u + w0 * (r0 != 0 ? flt0[x] : u) + w2 * (r1 != 0 ? flt1[x] : u);
        target[x] = (short)Math.Clamp(_Round2(v, _SgrRstBits + _SgrPrjBits), 0, maxSample);
      }
    }
  }

  /// <summary>
  /// AV1 7.17.3 box filter process. Pass 0 uses a 5x5 box and only odd rows of the intermediate
  /// arrays; pass 1 uses a 3x3 box and all rows.
  /// </summary>
  private static void _BoxFilter(_Work work, int w, int h, int set, int pass, int bitDepth) {
    var r = Av1PostFilterTables.SgrParams[set * 4 + pass];

    // The specification computes s = ((1 << SGRPROJ_MTABLE_BITS) + n2e / 2) / n2e from the coded
    // eps; libaom - and therefore Av1PostFilterTables.SgrParams - stores the result of that
    // division directly, so the values look nothing like the eps column in 7.17.3.
    var s = (uint)Av1PostFilterTables.SgrParams[set * 4 + 2 + pass];
    var n = (2 * r + 1) * (2 * r + 1);
    var oneOverN = (uint)Av1PostFilterTables.OneByX[n - 1];
    var bdShift = bitDepth - 8;

    // A and B carry one extra sample of border on every side: entry (0, 0) lies above left of the
    // first sample.
    for (var i = -1; i < h + 1; i += pass == 0 ? 2 : 1) {
      var sums = work.ColumnSums.AsSpan(0, w + 2 * _Border);
      var squares = work.ColumnSquares.AsSpan(0, w + 2 * _Border);
      sums.Clear();
      squares.Clear();
      for (var dy = -r; dy <= r; ++dy) {
        var row = work.Source.AsSpan((i + dy + _Border) * _Stride, sums.Length);
        var x = 0;
        for (; x <= row.Length - Vector<int>.Count; x += Vector<int>.Count) {
          var v = new Vector<int>(row[x..]);
          (new Vector<int>(sums[x..]) + v).CopyTo(sums[x..]);
          (new Vector<int>(squares[x..]) + v * v).CopyTo(squares[x..]);
        }

        for (; x < row.Length; ++x) {
          sums[x] += row[x];
          squares[x] += row[x] * row[x];
        }
      }

      var a = work.A.AsSpan((i + 1) * _Stride, w + 2);
      var b = work.B.AsSpan((i + 1) * _Stride, w + 2);
      var first = _Border - 1 - r;
      var sum = 0;
      var square = 0;
      for (var x = first; x < first + 2 * r; ++x) {
        sum += sums[x];
        square += squares[x];
      }

      for (var j = 0; j < a.Length; ++j) {
        sum += sums[first + j + 2 * r];
        square += squares[first + j + 2 * r];
        var d = _Round2(sum, bdShift);

        // Popoviciu bounds p below 2^26, but p * s only fits in 32 bits unsigned.
        var p = (uint)Math.Max(0, _Round2(square, 2 * bdShift) * n - d * d);
        var z = (p * s + (1u << (_SgrMTableBits - 1))) >> _SgrMTableBits;

        // Saturating z == 0 to 1 rather than 0 keeps (256 - a2) inside 8 bits.
        var a2 = (uint)Av1PostFilterTables.XByXPlus1[Math.Min(z, 255)];
        a[j] = (int)a2;
        b[j] = (int)((((1u << _SgrBits) - a2) * (uint)sum * oneOverN + (1u << (_SgrRecipBits - 1))) >> _SgrRecipBits);
        sum -= sums[first + j];
        square -= squares[first + j];
      }
    }

    for (var i = 0; i < h; ++i) {
      var source = work.Source.AsSpan((i + _Border) * _Stride + _Border, w);
      var output = work.Filtered[pass].AsSpan(i * _Stride, w);
      if (pass == 0 && (i & 1) != 0) {
        // Pass 0 leaves the even rows of A and B unused, so its odd rows carry a smaller weight sum.
        _Weigh(work, i + 1, 5, 6, 0, 0, 0, source, output, _SgrBits + 4 - _SgrRstBits);
      } else if (pass == 0)
        _Weigh(work, i + 1, 0, 0, 5, 6, _Stride, source, output, _SgrBits + 5 - _SgrRstBits);
      else
        _Weigh(work, i + 1, 4, 4, 3, 4, _Stride, source, output, _SgrBits + 5 - _SgrRstBits);
    }
  }

  /// <summary>Weighs the three by three neighbourhood in A and B: the outer and inner weight of its
  /// own row and those of the two rows <paramref name="distance"/> away.</summary>
  private static void _Weigh(
    _Work work, int row, int ownOuter, int ownInner, int outer, int inner, int distance,
    ReadOnlySpan<int> source, Span<int> output, int shift) {
    ReadOnlySpan<int> own = work.A.AsSpan(row * _Stride);
    ReadOnlySpan<int> ownB = work.B.AsSpan(row * _Stride);
    ReadOnlySpan<int> above = work.A.AsSpan(row * _Stride - distance);
    ReadOnlySpan<int> aboveB = work.B.AsSpan(row * _Stride - distance);
    ReadOnlySpan<int> below = work.A.AsSpan(row * _Stride + distance);
    ReadOnlySpan<int> belowB = work.B.AsSpan(row * _Stride + distance);
    var x = 0;
    for (; x <= output.Length - Vector<int>.Count; x += Vector<int>.Count) {
      var a = _At(own, x + 1) * ownInner + (_At(own, x) + _At(own, x + 2)) * ownOuter
        + (_At(above, x + 1) + _At(below, x + 1)) * inner
        + (_At(above, x) + _At(above, x + 2) + _At(below, x) + _At(below, x + 2)) * outer;
      var b = _At(ownB, x + 1) * ownInner + (_At(ownB, x) + _At(ownB, x + 2)) * ownOuter
        + (_At(aboveB, x + 1) + _At(belowB, x + 1)) * inner
        + (_At(aboveB, x) + _At(aboveB, x + 2) + _At(belowB, x) + _At(belowB, x + 2)) * outer;
      ((a * _At(source, x) + b + new Vector<int>(1 << (shift - 1))) >> shift).CopyTo(output[x..]);
    }

    for (; x < output.Length; ++x) {
      var a = own[x + 1] * ownInner + (own[x] + own[x + 2]) * ownOuter
        + (above[x + 1] + below[x + 1]) * inner
        + (above[x] + above[x + 2] + below[x] + below[x + 2]) * outer;
      var b = ownB[x + 1] * ownInner + (ownB[x] + ownB[x + 2]) * ownOuter
        + (aboveB[x + 1] + belowB[x + 1]) * inner
        + (aboveB[x] + aboveB[x + 2] + belowB[x] + belowB[x + 2]) * outer;
      output[x] = _Round2(a * source[x] + b, shift);
    }
  }

  private static Vector<int> _At(ReadOnlySpan<int> values, int index) => new(values[index..]);

  /// <summary>AV1 4.7 Round2.</summary>
  private static int _Round2(int value, int n) => n == 0 ? value : (value + (1 << (n - 1))) >> n;
}
