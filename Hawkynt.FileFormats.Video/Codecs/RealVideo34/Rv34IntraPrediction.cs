using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>The 4x4 prediction modes, including the three RealVideo forms used when the samples below are missing.</summary>
internal enum Rv34Pred4x4 {
  Vertical,
  Horizontal,
  Dc,
  DiagonalDownLeft,
  DiagonalDownRight,
  VerticalRight,
  HorizontalDown,
  VerticalLeft,
  HorizontalUp,
  LeftDc,
  TopDc,
  Dc128,
  DiagonalDownLeftNoDown,
  HorizontalUpNoDown,
  VerticalLeftNoDown,
}

/// <summary>The 16x16 luma and 8x8 chroma prediction modes.</summary>
internal enum Rv34PredBlock {
  Dc,
  Horizontal,
  Vertical,
  Plane,
  LeftDc,
  TopDc,
  Dc128,
}

/// <summary>
/// Intra prediction for RealVideo 3 and 4, which both use FFmpeg's H.264 predictors in their RealVideo 4
/// configuration.
/// </summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/h264pred.c</c> and <c>h264pred_template.c</c> (LGPL-2.1-or-later):
/// the H.264 4x4 modes, the RealVideo 4 replacements for diagonal-down-left, vertical-left and
/// horizontal-up (which also read the samples below-left), their "no down" forms, RealVideo 4's plane
/// prediction and its whole-block chroma DC predictors.
/// </remarks>
internal static class Rv34IntraPrediction {

  /// <summary>RealVideo's nine 4x4 intra types in the order the bitstream numbers them.</summary>
  internal static readonly Rv34Pred4x4[] FromItype = [
    Rv34Pred4x4.Dc, Rv34Pred4x4.Vertical, Rv34Pred4x4.Horizontal, Rv34Pred4x4.DiagonalDownRight,
    Rv34Pred4x4.DiagonalDownLeft, Rv34Pred4x4.VerticalRight, Rv34Pred4x4.VerticalLeft,
    Rv34Pred4x4.HorizontalUp, Rv34Pred4x4.HorizontalDown,
  ];

  /// <summary>RealVideo's four 16x16 intra types in bitstream order.</summary>
  internal static readonly Rv34PredBlock[] FromItype16 = [
    Rv34PredBlock.Dc, Rv34PredBlock.Vertical, Rv34PredBlock.Horizontal, Rv34PredBlock.Plane,
  ];

  /// <summary>Predicts one 4x4 block; <paramref name="topRight"/> holds the four samples beyond the top edge.</summary>
  internal static void Predict4x4(Rv34Pred4x4 mode, byte[] p, int at, int stride, ReadOnlySpan<byte> topRight) {
    int tr0 = topRight[0], tr1 = topRight[1], tr2 = topRight[2], tr3 = topRight[3];
    int T(int i) => p[at - stride + i];
    int L(int i) => p[at - 1 + i * stride];
    void S(int x, int y, int v) => p[at + x + y * stride] = (byte)v;
    int TR(int i) => i switch { 4 => tr0, 5 => tr1, 6 => tr2, _ => tr3 };

    switch (mode) {
      case Rv34Pred4x4.Vertical:
        for (var y = 0; y < 4; ++y)
          for (var x = 0; x < 4; ++x)
            S(x, y, T(x));
        return;
      case Rv34Pred4x4.Horizontal:
        for (var y = 0; y < 4; ++y)
          for (var x = 0; x < 4; ++x)
            S(x, y, L(y));
        return;
      case Rv34Pred4x4.Dc:
        _Fill4(p, at, stride, (T(0) + T(1) + T(2) + T(3) + L(0) + L(1) + L(2) + L(3) + 4) >> 3);
        return;
      case Rv34Pred4x4.LeftDc:
        _Fill4(p, at, stride, (L(0) + L(1) + L(2) + L(3) + 2) >> 2);
        return;
      case Rv34Pred4x4.TopDc:
        _Fill4(p, at, stride, (T(0) + T(1) + T(2) + T(3) + 2) >> 2);
        return;
      case Rv34Pred4x4.Dc128:
        _Fill4(p, at, stride, 128);
        return;
    }

    int t0 = T(0), t1 = T(1), t2 = T(2), t3 = T(3);
    int t4 = TR(4), t5 = TR(5), t6 = TR(6), t7 = TR(7);
    int l0 = L(0), l1 = L(1), l2 = L(2), l3 = L(3);

    switch (mode) {
      case Rv34Pred4x4.DiagonalDownRight: {
        var lt = p[at - 1 - stride];
        S(0, 3, (l3 + 2 * l2 + l1 + 2) >> 2);
        S(0, 2, (l2 + 2 * l1 + l0 + 2) >> 2); S(1, 3, (l2 + 2 * l1 + l0 + 2) >> 2);
        var v = (l1 + 2 * l0 + lt + 2) >> 2; S(0, 1, v); S(1, 2, v); S(2, 3, v);
        v = (l0 + 2 * lt + t0 + 2) >> 2; S(0, 0, v); S(1, 1, v); S(2, 2, v); S(3, 3, v);
        v = (lt + 2 * t0 + t1 + 2) >> 2; S(1, 0, v); S(2, 1, v); S(3, 2, v);
        v = (t0 + 2 * t1 + t2 + 2) >> 2; S(2, 0, v); S(3, 1, v);
        S(3, 0, (t1 + 2 * t2 + t3 + 2) >> 2);
        return;
      }
      case Rv34Pred4x4.VerticalRight: {
        var lt = p[at - 1 - stride];
        var v = (lt + t0 + 1) >> 1; S(0, 0, v); S(1, 2, v);
        v = (t0 + t1 + 1) >> 1; S(1, 0, v); S(2, 2, v);
        v = (t1 + t2 + 1) >> 1; S(2, 0, v); S(3, 2, v);
        S(3, 0, (t2 + t3 + 1) >> 1);
        v = (l0 + 2 * lt + t0 + 2) >> 2; S(0, 1, v); S(1, 3, v);
        v = (lt + 2 * t0 + t1 + 2) >> 2; S(1, 1, v); S(2, 3, v);
        v = (t0 + 2 * t1 + t2 + 2) >> 2; S(2, 1, v); S(3, 3, v);
        S(3, 1, (t1 + 2 * t2 + t3 + 2) >> 2);
        S(0, 2, (lt + 2 * l0 + l1 + 2) >> 2);
        S(0, 3, (l0 + 2 * l1 + l2 + 2) >> 2);
        return;
      }
      case Rv34Pred4x4.HorizontalDown: {
        var lt = p[at - 1 - stride];
        var v = (lt + l0 + 1) >> 1; S(0, 0, v); S(2, 1, v);
        v = (l0 + 2 * lt + t0 + 2) >> 2; S(1, 0, v); S(3, 1, v);
        S(2, 0, (lt + 2 * t0 + t1 + 2) >> 2);
        S(3, 0, (t0 + 2 * t1 + t2 + 2) >> 2);
        v = (l0 + l1 + 1) >> 1; S(0, 1, v); S(2, 2, v);
        v = (lt + 2 * l0 + l1 + 2) >> 2; S(1, 1, v); S(3, 2, v);
        v = (l1 + l2 + 1) >> 1; S(0, 2, v); S(2, 3, v);
        v = (l0 + 2 * l1 + l2 + 2) >> 2; S(1, 2, v); S(3, 3, v);
        S(0, 3, (l2 + l3 + 1) >> 1);
        S(1, 3, (l1 + 2 * l2 + l3 + 2) >> 2);
        return;
      }
      case Rv34Pred4x4.DiagonalDownLeft: {
        int l4 = L(4), l5 = L(5), l6 = L(6), l7 = L(7);
        S(0, 0, (t0 + t2 + 2 * t1 + 2 + l0 + l2 + 2 * l1 + 2) >> 3);
        var v = (t1 + t3 + 2 * t2 + 2 + l1 + l3 + 2 * l2 + 2) >> 3; S(1, 0, v); S(0, 1, v);
        v = (t2 + t4 + 2 * t3 + 2 + l2 + l4 + 2 * l3 + 2) >> 3; S(2, 0, v); S(1, 1, v); S(0, 2, v);
        v = (t3 + t5 + 2 * t4 + 2 + l3 + l5 + 2 * l4 + 2) >> 3; S(3, 0, v); S(2, 1, v); S(1, 2, v); S(0, 3, v);
        v = (t4 + t6 + 2 * t5 + 2 + l4 + l6 + 2 * l5 + 2) >> 3; S(3, 1, v); S(2, 2, v); S(1, 3, v);
        v = (t5 + t7 + 2 * t6 + 2 + l5 + l7 + 2 * l6 + 2) >> 3; S(3, 2, v); S(2, 3, v);
        S(3, 3, (t6 + t7 + 1 + l6 + l7 + 1) >> 2);
        return;
      }
      case Rv34Pred4x4.DiagonalDownLeftNoDown: {
        S(0, 0, (t0 + t2 + 2 * t1 + 2 + l0 + l2 + 2 * l1 + 2) >> 3);
        var v = (t1 + t3 + 2 * t2 + 2 + l1 + l3 + 2 * l2 + 2) >> 3; S(1, 0, v); S(0, 1, v);
        v = (t2 + t4 + 2 * t3 + 2 + l2 + 3 * l3 + 2) >> 3; S(2, 0, v); S(1, 1, v); S(0, 2, v);
        v = (t3 + t5 + 2 * t4 + 2 + l3 * 4 + 2) >> 3; S(3, 0, v); S(2, 1, v); S(1, 2, v); S(0, 3, v);
        v = (t4 + t6 + 2 * t5 + 2 + l3 * 4 + 2) >> 3; S(3, 1, v); S(2, 2, v); S(1, 3, v);
        v = (t5 + t7 + 2 * t6 + 2 + l3 * 4 + 2) >> 3; S(3, 2, v); S(2, 3, v);
        S(3, 3, (t6 + t7 + 1 + 2 * l3 + 1) >> 2);
        return;
      }
      case Rv34Pred4x4.VerticalLeft:
      case Rv34Pred4x4.VerticalLeftNoDown: {
        var l4 = mode == Rv34Pred4x4.VerticalLeft ? L(4) : l3;
        S(0, 0, (2 * t0 + 2 * t1 + l1 + 2 * l2 + l3 + 4) >> 3);
        var v = (t1 + t2 + 1) >> 1; S(1, 0, v); S(0, 2, v);
        v = (t2 + t3 + 1) >> 1; S(2, 0, v); S(1, 2, v);
        v = (t3 + t4 + 1) >> 1; S(3, 0, v); S(2, 2, v);
        S(3, 2, (t4 + t5 + 1) >> 1);
        S(0, 1, (t0 + 2 * t1 + t2 + l2 + 2 * l3 + l4 + 4) >> 3);
        v = (t1 + 2 * t2 + t3 + 2) >> 2; S(1, 1, v); S(0, 3, v);
        v = (t2 + 2 * t3 + t4 + 2) >> 2; S(2, 1, v); S(1, 3, v);
        v = (t3 + 2 * t4 + t5 + 2) >> 2; S(3, 1, v); S(2, 3, v);
        S(3, 3, (t4 + 2 * t5 + t6 + 2) >> 2);
        return;
      }
      case Rv34Pred4x4.HorizontalUp: {
        int l4 = L(4), l5 = L(5), l6 = L(6);
        S(0, 0, (t1 + 2 * t2 + t3 + 2 * l0 + 2 * l1 + 4) >> 3);
        S(1, 0, (t2 + 2 * t3 + t4 + l0 + 2 * l1 + l2 + 4) >> 3);
        var v = (t3 + 2 * t4 + t5 + 2 * l1 + 2 * l2 + 4) >> 3; S(2, 0, v); S(0, 1, v);
        v = (t4 + 2 * t5 + t6 + l1 + 2 * l2 + l3 + 4) >> 3; S(3, 0, v); S(1, 1, v);
        v = (t5 + 2 * t6 + t7 + 2 * l2 + 2 * l3 + 4) >> 3; S(2, 1, v); S(0, 2, v);
        v = (t6 + 3 * t7 + l2 + 3 * l3 + 4) >> 3; S(3, 1, v); S(1, 2, v);
        v = (l3 + 2 * l4 + l5 + 2) >> 2; S(3, 2, v); S(1, 3, v);
        v = (t6 + t7 + l3 + l4 + 2) >> 2; S(0, 3, v); S(2, 2, v);
        S(2, 3, (l4 + l5 + 1) >> 1);
        S(3, 3, (l4 + 2 * l5 + l6 + 2) >> 2);
        return;
      }
      case Rv34Pred4x4.HorizontalUpNoDown: {
        S(0, 0, (t1 + 2 * t2 + t3 + 2 * l0 + 2 * l1 + 4) >> 3);
        S(1, 0, (t2 + 2 * t3 + t4 + l0 + 2 * l1 + l2 + 4) >> 3);
        var v = (t3 + 2 * t4 + t5 + 2 * l1 + 2 * l2 + 4) >> 3; S(2, 0, v); S(0, 1, v);
        v = (t4 + 2 * t5 + t6 + l1 + 2 * l2 + l3 + 4) >> 3; S(3, 0, v); S(1, 1, v);
        v = (t5 + 2 * t6 + t7 + 2 * l2 + 2 * l3 + 4) >> 3; S(2, 1, v); S(0, 2, v);
        v = (t6 + 3 * t7 + l2 + 3 * l3 + 4) >> 3; S(3, 1, v); S(1, 2, v);
        S(3, 2, l3); S(1, 3, l3);
        v = (t6 + t7 + 2 * l3 + 2) >> 2; S(0, 3, v); S(2, 2, v);
        S(2, 3, l3); S(3, 3, l3);
        return;
      }
    }

    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a 4x4 prediction mode.");
  }

  private static void _Fill4(byte[] p, int at, int stride, int value) {
    for (var y = 0; y < 4; ++y)
      p.AsSpan(at + y * stride, 4).Fill((byte)value);
  }

  private static void _Fill(byte[] p, int at, int stride, int size, int value) {
    for (var y = 0; y < size; ++y)
      p.AsSpan(at + y * stride, size).Fill((byte)value);
  }

  /// <summary>Predicts the 16x16 luma block.</summary>
  internal static void Predict16x16(Rv34PredBlock mode, byte[] p, int at, int stride) {
    switch (mode) {
      case Rv34PredBlock.Vertical:
        for (var y = 0; y < 16; ++y)
          p.AsSpan(at - stride, 16).CopyTo(p.AsSpan(at + y * stride, 16));
        return;
      case Rv34PredBlock.Horizontal:
        for (var y = 0; y < 16; ++y)
          p.AsSpan(at + y * stride, 16).Fill(p[at + y * stride - 1]);
        return;
      case Rv34PredBlock.Dc: {
        var dc = 0;
        for (var i = 0; i < 16; ++i)
          dc += p[at - 1 + i * stride] + p[at + i - stride];
        _Fill(p, at, stride, 16, (dc + 16) >> 5);
        return;
      }
      case Rv34PredBlock.LeftDc: {
        var dc = 0;
        for (var i = 0; i < 16; ++i)
          dc += p[at - 1 + i * stride];
        _Fill(p, at, stride, 16, (dc + 8) >> 4);
        return;
      }
      case Rv34PredBlock.TopDc: {
        var dc = 0;
        for (var i = 0; i < 16; ++i)
          dc += p[at + i - stride];
        _Fill(p, at, stride, 16, (dc + 8) >> 4);
        return;
      }
      case Rv34PredBlock.Dc128:
        _Fill(p, at, stride, 16, 128);
        return;
      case Rv34PredBlock.Plane:
        _PlaneRv40(p, at, stride);
        return;
    }

    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a 16x16 prediction mode.");
  }

  /// <summary><c>pred16x16_plane_compat</c> with RealVideo 4's gradient scaling.</summary>
  private static void _PlaneRv40(byte[] p, int at, int stride) {
    var src0 = at + 7 - stride;
    var src1 = at + 8 * stride - 1;
    var src2 = src1 - 2 * stride;
    var h = p[src0 + 1] - p[src0 - 1];
    var v = p[src1] - p[src2];
    for (var k = 2; k <= 8; ++k) {
      src1 += stride;
      src2 -= stride;
      h += k * (p[src0 + k] - p[src0 - k]);
      v += k * (p[src1] - p[src2]);
    }

    h = (h + (h >> 2)) >> 4;
    v = (v + (v >> 2)) >> 4;

    var a = 16 * (p[src1] + p[src2 + 16] + 1) - 7 * (v + h);
    for (var j = 0; j < 16; ++j) {
      var b = a;
      a += v;
      for (var i = 0; i < 16; ++i) {
        p[at + j * stride + i] = Rv34Dsp.Clip(b >> 5);
        b += h;
      }
    }
  }

  /// <summary>Predicts one 8x8 chroma block with RealVideo 4's whole-block DC predictors.</summary>
  internal static void Predict8x8(Rv34PredBlock mode, byte[] p, int at, int stride) {
    switch (mode) {
      case Rv34PredBlock.Vertical:
        for (var y = 0; y < 8; ++y)
          p.AsSpan(at - stride, 8).CopyTo(p.AsSpan(at + y * stride, 8));
        return;
      case Rv34PredBlock.Horizontal:
        for (var y = 0; y < 8; ++y)
          p.AsSpan(at + y * stride, 8).Fill(p[at + y * stride - 1]);
        return;
      case Rv34PredBlock.Dc: {
        var dc = 0;
        for (var i = 0; i < 8; ++i)
          dc += p[at - 1 + i * stride] + p[at + i - stride];
        _Fill(p, at, stride, 8, (dc + 8) >> 4);
        return;
      }
      case Rv34PredBlock.LeftDc: {
        var dc = 0;
        for (var i = 0; i < 8; ++i)
          dc += p[at - 1 + i * stride];
        _Fill(p, at, stride, 8, (dc + 4) >> 3);
        return;
      }
      case Rv34PredBlock.TopDc: {
        var dc = 0;
        for (var i = 0; i < 8; ++i)
          dc += p[at + i - stride];
        _Fill(p, at, stride, 8, (dc + 4) >> 3);
        return;
      }
      case Rv34PredBlock.Dc128:
        _Fill(p, at, stride, 8, 128);
        return;
    }

    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not an 8x8 chroma prediction mode.");
  }
}
