using System;

namespace FileFormat.Codecs.H266;

/// <summary>The deblocking filter (clause 8.8.3.6).</summary>
internal sealed partial class H266PictureDecoder {

  /// <summary>Table 43: the thresholds by quantiser.</summary>
  private static ReadOnlySpan<ushort> _TC => [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    0, 0, 3, 4, 4, 4, 4, 5, 5, 5, 5, 7, 7, 8, 9, 10,
    10, 11, 13, 14, 15, 17, 19, 21, 24, 25, 29, 33, 36, 41, 45, 51,
    57, 64, 71, 80, 89, 100, 112, 125, 141, 157, 177, 198, 222, 250, 280, 314,
    352, 395,
  ];

  private static ReadOnlySpan<byte> _BETA => [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 20, 22, 24,
    26, 28, 30, 32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56,
    58, 60, 62, 64, 66, 68, 70, 72, 74, 76, 78, 80, 82, 84, 86, 88,
  ];

  /// <summary>By reach, how much of the mean the samples from the edge outwards take, and how far they may change.</summary>
  private static ReadOnlySpan<byte> _Means(int reach) => reach switch {
    3 => [53, 32, 11],
    5 => [58, 45, 32, 19, 6],
    _ => [59, 50, 41, 32, 23, 14, 5],
  };

  private static ReadOnlySpan<byte> _Limits(int reach) => reach == 3 ? [6, 4, 2] : [6, 5, 4, 3, 2, 1, 1];

  /// <summary>Smooths all edges of one direction in a stripe of coding tree blocks: a row of them for vertical edges, a column for horizontal ones.</summary>
  private void _Deblock(int direction, int stripe) {
    var across = direction == 0 ? this._motionRows : this._motionStride;
    var along = direction == 0 ? this._motionStride : this._motionRows;
    var cells = this._sps.CtbSize >> 2;
    var end = Math.Min(across, (stripe + 1) * cells);
    var luma = this._lumaEdges[direction];
    var chroma = this._chromaEdges[direction];
    var hasChroma = this._chromaCount > 1;
    for (var i = stripe * cells; i < end; ++i)
    for (var j = 1; j < along; ++j) {
      var (x, y) = direction == 0 ? (j, i) : (i, j);
      var at = y * this._motionStride + x;
      if (luma[at] != 0)
        this._DeblockLuma(x << 2, y << 2, luma[at], direction);
      if (!hasChroma || chroma[at] == 0)
        continue;

      if ((chroma[at] & 3) != 0)
        this._DeblockChroma(x << 2, y << 2, chroma[at] & 3, 1, direction);
      if (chroma[at] >> 2 != 0)
        this._DeblockChroma(x << 2, y << 2, chroma[at] >> 2, 2, direction);
    }
  }

  private (int Beta, int Tc) _FindThresholds(H266DeblockingOffsets offsets, int component, int qp, int strength) {
    var beta = _BETA[H266Math.Clip(qp + offsets.Beta[component], 0, 63)] << (this._bitDepth - 8);
    int tc = _TC[H266Math.Clip(qp + 2 * (strength - 1) + offsets.Tc[component], 0, 65)];
    tc = this._bitDepth < 10 ? (tc + (1 << (9 - this._bitDepth))) >> (10 - this._bitDepth) : tc << (this._bitDepth - 10);
    return (beta, tc);
  }

  private (bool Before, bool After) _FindPalettes(int cell, int otherCell, int tree) => this._sps.HasPalette
    ? (this._modes[tree][otherCell] == H266CodingMode.Palette, this._modes[tree][cell] == H266CodingMode.Palette)
    : (false, false);

  private void _DeblockLuma(int x, int y, int edge, int direction) {
    var strength = edge & 3;
    var before = edge >> 2 & 7;
    var after = edge >> 5;
    var cell = this._CellOf(x, y);
    var otherCell = this._CellOf(x - (direction ^ 1), y - direction);
    var qp = (this._lumaQp[cell] + this._lumaQp[otherCell] + 1) >> 1;
    var stride = this._picture.Widths[0];
    var (step, line) = direction == 0 ? (1, stride) : (stride, 1);
    var samples = this._picture.Planes[0];
    var at = y * stride + x;
    if (this._sps.HasLadf) {
      var level = (samples[at] + samples[at - step] + samples[at + 3 * line] + samples[at + 3 * line - step]) >> 2;
      var offset = this._sps.LadfOffsets[0];
      for (var i = 1; i < this._sps.LadfOffsets.Length && level > this._sps.LadfThresholds[i]; ++i)
        offset = this._sps.LadfOffsets[i];

      qp += offset;
    }

    var (beta, tc) = this._FindThresholds(this._sliceOf[this._CtbAt(x, y)]!.Header.Deblocking, 0, qp, strength);
    if (tc == 0)
      return;

    var (keepsBefore, keepsAfter) = this._FindPalettes(cell, otherCell, 0);
    var last = at + 3 * line;
    var before0 = _Curve(at - step, -step);
    var after0 = _Curve(at, step);
    var before3 = _Curve(last - step, -step);
    var after3 = _Curve(last, step);
    var limit = (tc * 5 + 1) >> 1;
    var isLongBefore = before > 3 && !(direction == 1 && (y & this._ctbMask) == 0);
    var isLongAfter = after > 3;
    if (isLongBefore || isLongAfter) {
      var reachBefore = isLongBefore ? before : 3;
      var reachAfter = isLongAfter ? after : 3;
      var first = (isLongBefore ? (before0 + _Curve(at - 4 * step, -step) + 1) >> 1 : before0)
        + (isLongAfter ? (after0 + _Curve(at + 3 * step, step) + 1) >> 1 : after0);
      var second = (isLongBefore ? (before3 + _Curve(last - 4 * step, -step) + 1) >> 1 : before3)
        + (isLongAfter ? (after3 + _Curve(last + 3 * step, step) + 1) >> 1 : after3);
      if (first + second < beta
          && 2 * first < beta >> 4 && 2 * second < beta >> 4
          && _IsFlat(at) && _IsFlat(last)) {
        for (var i = 0; i < 4; ++i)
          _SmoothLong(samples, at + i * line, step, tc, reachBefore, reachAfter, keepsBefore, keepsAfter);

        return;
      }

      before = isLongBefore ? before : 3;
      after = isLongAfter ? after : 3;

      bool _IsFlat(int place) => _Slope(place - step, -step, reachBefore) + _Slope(place, step, reachAfter) < beta * 3 >> 5
        && Math.Abs(samples[place] - samples[place - step]) < limit;
    }

    if (before0 + after0 + before3 + after3 >= beta)
      return;

    if (before > 2 && after > 2 && _IsSmooth(at, before0 + after0) && _IsSmooth(last, before3 + after3)) {
      for (var i = 0; i < 4; ++i)
        _SmoothStrongly(samples, at + i * line, step, tc, keepsBefore, keepsAfter);

      return;
    }

    var side = (beta + (beta >> 1)) >> 3;
    var isWide = before > 1 && after > 1;
    for (var i = 0; i < 4; ++i)
      this._SmoothWeakly(
        samples, at + i * line, step, tc, keepsBefore, keepsAfter, isWide && before0 + before3 < side, isWide && after0 + after3 < side);

    return;

    int _Curve(int place, int outwards) => Math.Abs(samples[place + 2 * outwards] - 2 * samples[place + outwards] + samples[place]);

    int _Slope(int place, int outwards, int reach) {
      int far = samples[place + 3 * outwards];
      var slope = Math.Abs(far - samples[place]);
      if (reach == 3)
        return slope;

      if (reach == 7)
        slope += Math.Abs(samples[place + 7 * outwards] - samples[place + 6 * outwards] - samples[place + 5 * outwards] + samples[place + 4 * outwards]);

      return (slope + Math.Abs(far - samples[place + reach * outwards]) + 1) >> 1;
    }

    bool _IsSmooth(int place, int curve) => 2 * curve < beta >> 2
      && Math.Abs(samples[place - 4 * step] - samples[place - step]) + Math.Abs(samples[place + 3 * step] - samples[place]) < beta >> 3
      && Math.Abs(samples[place - step] - samples[place]) < limit;
  }

  /// <summary>Clause 8.8.3.6.8: both sides run straight from a mean at the edge to where the filter ends.</summary>
  private static void _SmoothLong(ushort[] samples, int at, int step, int tc, int before, int after, bool keepsBefore, bool keepsAfter) {
    Span<int> p = stackalloc int[8];
    Span<int> q = stackalloc int[8];
    for (var i = 0; i <= before; ++i)
      p[i] = samples[at - (i + 1) * step];
    for (var i = 0; i <= after; ++i)
      q[i] = samples[at + i * step];

    var mean = (before, after) switch {
      (5, 5) => (p[4] + p[3] + 2 * (p[2] + p[1] + p[0] + q[0] + q[1] + q[2]) + q[3] + q[4] + 8) >> 4,
      (7, 7) => (p[6] + p[5] + p[4] + p[3] + p[2] + p[1] + 2 * (p[0] + q[0]) + q[1] + q[2] + q[3] + q[4] + q[5] + q[6] + 8) >> 4,
      (5, 7) or (7, 5) => (p[5] + p[4] + p[3] + p[2] + 2 * (p[1] + p[0] + q[0] + q[1]) + q[2] + q[3] + q[4] + q[5] + 8) >> 4,
      (3, 5) or (5, 3) => (p[3] + p[2] + p[1] + p[0] + q[0] + q[1] + q[2] + q[3] + 4) >> 3,
      (3, 7) => (2 * (p[2] + p[1] + p[0] + q[0]) + p[0] + p[1] + q[1] + q[2] + q[3] + q[4] + q[5] + q[6] + 8) >> 4,
      _ => (p[6] + p[5] + p[4] + p[3] + p[2] + p[1] + 2 * (q[2] + q[1] + q[0] + p[0]) + q[0] + q[1] + 8) >> 4,
    };
    if (!keepsBefore)
      _Blend(p, before, at - step, -step);
    if (!keepsAfter)
      _Blend(q, after, at, step);

    return;

    void _Blend(ReadOnlySpan<int> side, int reach, int place, int outwards) {
      var end = (side[reach] + side[reach - 1] + 1) >> 1;
      var means = _Means(reach);
      var limits = _Limits(reach);
      for (var i = 0; i < means.Length; ++i, place += outwards) {
        var limit = tc * limits[i] >> 1;
        samples[place] = (ushort)H266Math.Clip((mean * means[i] + end * (64 - means[i]) + 32) >> 6, side[i] - limit, side[i] + limit);
      }
    }
  }

  private static void _SmoothStrongly(ushort[] samples, int at, int step, int tc, bool keepsBefore, bool keepsAfter) {
    int p3 = samples[at - 4 * step], p2 = samples[at - 3 * step], p1 = samples[at - 2 * step], p0 = samples[at - step];
    int q0 = samples[at], q1 = samples[at + step], q2 = samples[at + 2 * step], q3 = samples[at + 3 * step];
    if (!keepsBefore) {
      samples[at - step] = (ushort)H266Math.Clip((p2 + 2 * p1 + 2 * p0 + 2 * q0 + q1 + 4) >> 3, p0 - 3 * tc, p0 + 3 * tc);
      samples[at - 2 * step] = (ushort)H266Math.Clip((p2 + p1 + p0 + q0 + 2) >> 2, p1 - 2 * tc, p1 + 2 * tc);
      samples[at - 3 * step] = (ushort)H266Math.Clip((2 * p3 + 3 * p2 + p1 + p0 + q0 + 4) >> 3, p2 - tc, p2 + tc);
    }

    if (keepsAfter)
      return;

    samples[at] = (ushort)H266Math.Clip((p1 + 2 * p0 + 2 * q0 + 2 * q1 + q2 + 4) >> 3, q0 - 3 * tc, q0 + 3 * tc);
    samples[at + step] = (ushort)H266Math.Clip((p0 + q0 + q1 + q2 + 2) >> 2, q1 - 2 * tc, q1 + 2 * tc);
    samples[at + 2 * step] = (ushort)H266Math.Clip((2 * q3 + 3 * q2 + q1 + q0 + p0 + 4) >> 3, q2 - tc, q2 + tc);
  }

  private void _SmoothWeakly(ushort[] samples, int at, int step, int tc, bool keepsBefore, bool keepsAfter, bool isWideBefore, bool isWideAfter) {
    int p2 = samples[at - 3 * step], p1 = samples[at - 2 * step], p0 = samples[at - step];
    int q0 = samples[at], q1 = samples[at + step], q2 = samples[at + 2 * step];
    var maximum = this._sampleMaximum;
    var delta = (9 * (q0 - p0) - 3 * (q1 - p1) + 8) >> 4;
    if (Math.Abs(delta) >= 10 * tc)
      return;

    delta = H266Math.Clip(delta, -tc, tc);
    var half = tc >> 1;
    if (!keepsBefore) {
      samples[at - step] = (ushort)H266Math.ClipSample(p0 + delta, maximum);
      if (isWideBefore)
        samples[at - 2 * step] = (ushort)H266Math.ClipSample(p1 + H266Math.Clip((((p2 + p0 + 1) >> 1) - p1 + delta) >> 1, -half, half), maximum);
    }

    if (keepsAfter)
      return;

    samples[at] = (ushort)H266Math.ClipSample(q0 - delta, maximum);
    if (isWideAfter)
      samples[at + step] = (ushort)H266Math.ClipSample(q1 + H266Math.Clip((((q2 + q0 + 1) >> 1) - q1 - delta) >> 1, -half, half), maximum);
  }

  private void _DeblockChroma(int x, int y, int strength, int component, int direction) {
    var cell = y / 4 * this._motionStride + x / 4;
    var other = cell - (direction == 0 ? 1 : this._motionStride);
    var qps = this._chromaQp[component];
    var qp = (qps[cell] + qps[other] - 2 * this._sps.QpBdOffset + 1) >> 1;
    var (beta, tc) = this._FindThresholds(this._sliceOf[this._CtbAt(x, y)]!.Header.Deblocking, component, qp, strength);
    if (tc == 0)
      return;

    var isLarge = (this._transformFlags[1][cell] & this._transformFlags[1][other]
      & (direction == 0 ? H266TransformFlags.IsWide8 : H266TransformFlags.IsHigh8)) != 0;
    if (!isLarge && strength != 2)
      return;

    var reachAfter = isLarge ? 3 : 1;
    var reachBefore = isLarge && !(direction == 1 && (y & this._ctbMask) == 0) ? 3 : 1;
    var stride = this._picture.Widths[component];
    var (step, line) = direction == 0 ? (1, stride) : (stride, 1);
    var samples = this._picture.Planes[component];
    var at = (y >> this._shiftY) * stride + (x >> this._shiftX);
    var lines = 4 >> (direction == 0 ? this._shiftY : this._shiftX);
    var (keepsBefore, keepsAfter) = this._FindPalettes(this._CellOf(x, y), this._CellOf(x - (direction ^ 1), y - direction), 1);
    if (reachAfter == 3) {
      var second = at + (lines - 1) * line;
      var firstCurve = _Curve(at);
      var secondCurve = _Curve(second);
      if (firstCurve + secondCurve >= beta || !_IsSmooth(at, firstCurve) || !_IsSmooth(second, secondCurve))
        reachBefore = reachAfter = 1;
    }

    var maximum = this._sampleMaximum;
    for (var i = 0; i < lines; ++i, at += line) {
      int p1 = samples[at - 2 * step], p0 = samples[at - step], q0 = samples[at], q1 = samples[at + step];
      if (reachAfter == 1) {
        var delta = H266Math.Clip((((q0 - p0) << 2) + p1 - q1 + 4) >> 3, -tc, tc);
        if (!keepsBefore)
          samples[at - step] = (ushort)H266Math.ClipSample(p0 + delta, maximum);
        if (!keepsAfter)
          samples[at] = (ushort)H266Math.ClipSample(q0 - delta, maximum);

        continue;
      }

      int q2 = samples[at + 2 * step], q3 = samples[at + 3 * step];
      var p2 = reachBefore == 3 ? samples[at - 3 * step] : p1;
      var p3 = reachBefore == 3 ? samples[at - 4 * step] : p1;
      if (!keepsBefore) {
        samples[at - step] = (ushort)H266Math.Clip((p3 + p2 + p1 + 2 * p0 + q0 + q1 + q2 + 4) >> 3, p0 - tc, p0 + tc);
        if (reachBefore == 3) {
          samples[at - 2 * step] = (ushort)H266Math.Clip((2 * p3 + p2 + 2 * p1 + p0 + q0 + q1 + 4) >> 3, p1 - tc, p1 + tc);
          samples[at - 3 * step] = (ushort)H266Math.Clip((3 * p3 + 2 * p2 + p1 + p0 + q0 + 4) >> 3, p2 - tc, p2 + tc);
        }
      }

      if (keepsAfter)
        continue;

      samples[at] = (ushort)H266Math.Clip((p2 + p1 + p0 + 2 * q0 + q1 + q2 + q3 + 4) >> 3, q0 - tc, q0 + tc);
      samples[at + step] = (ushort)H266Math.Clip((p1 + p0 + q0 + 2 * q1 + q2 + 2 * q3 + 4) >> 3, q1 - tc, q1 + tc);
      samples[at + 2 * step] = (ushort)H266Math.Clip((p0 + q0 + q1 + 2 * q2 + 3 * q3 + 4) >> 3, q2 - tc, q2 + tc);
    }

    return;

    int _Curve(int place) {
      int p1 = samples[place - 2 * step];
      var p2 = reachBefore == 3 ? samples[place - 3 * step] : p1;
      return Math.Abs(p2 - 2 * p1 + samples[place - step]) + Math.Abs(samples[place + 2 * step] - 2 * samples[place + step] + samples[place]);
    }

    bool _IsSmooth(int place, int curve) => 2 * curve < beta >> 2
      && Math.Abs(samples[place - (reachBefore == 3 ? 4 : 2) * step] - samples[place - step]) + Math.Abs(samples[place] - samples[place + 3 * step]) < beta >> 3
      && Math.Abs(samples[place - step] - samples[place]) < (tc * 5 + 1) >> 1;
  }
}
