using System;

namespace FileFormat.Codecs.Snow;

/// <summary>
/// Snow's motion compensation: sub-pixel block prediction and the overlapped blending of the four
/// blocks around every pixel.
/// </summary>
/// <remarks>
/// Converted from <c>mc_block</c>, <c>ff_snow_pred_block</c>, <c>add_yblock</c> and
/// <c>predict_slice</c> in FFmpeg's <c>libavcodec/snow.c</c> and <c>snow.h</c>, copyright (C) 2004
/// Michael Niedermayer, LGPL-2.1-or-later.
/// <para/>
/// A vector is in sixteenths of a pixel after scaling. Half-pixel samples come from a separable
/// filter — the fixed six-tap (1, -5, 20, 20, -5, 1) / 32 unless the stream states its own up to
/// eight taps — and every other position blends two of them, or four when the stream switches the
/// diagonal half-pixel off. FFmpeg also routes quarter-pixel vectors on square power-of-two blocks
/// through H.264's quarter-pixel functions; those compute exactly the same averages of the same
/// half-pixel samples, so one path serves both here.
/// <para/>
/// Reads outside the reference repeat its edge samples, as FFmpeg's emulated edge does.
/// </remarks>
internal static class SnowMotion {

  private const int _HTAPS_MAX = SnowState.HTapsMax;
  private const int _LOG2_OBMC_MAX = 6;

  /// <summary>How far the bilinear blend leans on the first of two samples, by sixteenth-pixel phase.</summary>
  private static ReadOnlySpan<byte> _WEIGHT => [
    8, 7, 6, 5, 4, 3, 2, 1,
    7, 7, 0, 0, 0, 0, 0, 1,
    6, 0, 6, 0, 0, 0, 2, 0,
    5, 0, 0, 5, 0, 3, 0, 0,
    4, 0, 0, 0, 4, 0, 0, 0,
    3, 0, 0, 5, 0, 3, 0, 0,
    2, 0, 6, 0, 0, 0, 2, 0,
    1, 7, 0, 0, 0, 0, 0, 1,
  ];

  /// <summary>Which two half-pixel planes a phase blends, as two nibbles; <c>0xcc</c> means all four.</summary>
  private static ReadOnlySpan<byte> _BRANE => [
    0x00, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x11, 0x12, 0x12, 0x12, 0x12, 0x12, 0x12, 0x12,
    0x04, 0x05, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x41, 0x15, 0x16, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x52,
    0x04, 0xcc, 0x05, 0xcc, 0xcc, 0xcc, 0x41, 0xcc, 0x15, 0xcc, 0x16, 0xcc, 0xcc, 0xcc, 0x52, 0xcc,
    0x04, 0xcc, 0xcc, 0x05, 0xcc, 0x41, 0xcc, 0xcc, 0x15, 0xcc, 0xcc, 0x16, 0xcc, 0x52, 0xcc, 0xcc,
    0x04, 0xcc, 0xcc, 0xcc, 0x41, 0xcc, 0xcc, 0xcc, 0x15, 0xcc, 0xcc, 0xcc, 0x16, 0xcc, 0xcc, 0xcc,
    0x04, 0xcc, 0xcc, 0x41, 0xcc, 0x05, 0xcc, 0xcc, 0x15, 0xcc, 0xcc, 0x52, 0xcc, 0x16, 0xcc, 0xcc,
    0x04, 0xcc, 0x41, 0xcc, 0xcc, 0xcc, 0x05, 0xcc, 0x15, 0xcc, 0x52, 0xcc, 0xcc, 0xcc, 0x16, 0xcc,
    0x04, 0x41, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x05, 0x15, 0x52, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x16,
    0x44, 0x45, 0x45, 0x45, 0x45, 0x45, 0x45, 0x45, 0x55, 0x56, 0x56, 0x56, 0x56, 0x56, 0x56, 0x56,
    0x48, 0x49, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x85, 0x59, 0x5A, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x96,
    0x48, 0xcc, 0x49, 0xcc, 0xcc, 0xcc, 0x85, 0xcc, 0x59, 0xcc, 0x5A, 0xcc, 0xcc, 0xcc, 0x96, 0xcc,
    0x48, 0xcc, 0xcc, 0x49, 0xcc, 0x85, 0xcc, 0xcc, 0x59, 0xcc, 0xcc, 0x5A, 0xcc, 0x96, 0xcc, 0xcc,
    0x48, 0xcc, 0xcc, 0xcc, 0x49, 0xcc, 0xcc, 0xcc, 0x59, 0xcc, 0xcc, 0xcc, 0x96, 0xcc, 0xcc, 0xcc,
    0x48, 0xcc, 0xcc, 0x85, 0xcc, 0x49, 0xcc, 0xcc, 0x59, 0xcc, 0xcc, 0x96, 0xcc, 0x5A, 0xcc, 0xcc,
    0x48, 0xcc, 0x85, 0xcc, 0xcc, 0xcc, 0x49, 0xcc, 0x59, 0xcc, 0x96, 0xcc, 0xcc, 0xcc, 0x5A, 0xcc,
    0x48, 0x85, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x49, 0x59, 0x96, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0x5A,
  ];

  /// <summary>Which half-pixel planes a blend source needs: 1 horizontal, 2 vertical, 4 diagonal.</summary>
  private static ReadOnlySpan<byte> _NEEDS => [0, 1, 0, 0, 2, 4, 2, 0, 0, 1, 0, 0, 15, 0, 0, 0];

  /// <summary>Scratch for one block's prediction; one per caller, so decoders can run side by side.</summary>
  internal sealed class Scratch {
    internal readonly byte[] Window = new byte[(32 + _HTAPS_MAX) * (32 + _HTAPS_MAX)];
    internal readonly short[] Intermediate = new short[64 * (32 + _HTAPS_MAX)];
    internal readonly byte[] Horizontal = new byte[64 * (32 + _HTAPS_MAX)];
    internal readonly byte[] Vertical = new byte[64 * (32 + _HTAPS_MAX)];
    internal readonly byte[] Diagonal = new byte[64 * (32 + _HTAPS_MAX)];
    internal readonly byte[][] Blocks = [new byte[32 * 32], new byte[32 * 32], new byte[32 * 32], new byte[32 * 32]];
  }

  private static byte _Clip(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

  /// <summary>
  /// Computes the overlapped-block motion-compensated prediction of a whole plane, in sixteenths
  /// (FFmpeg's <c>predict_plane</c> without the residual: what it would add, before rounding).
  /// </summary>
  internal static void PredictPlane(SnowState state, int planeIndex, int[] prediction, Scratch scratch) {
    var plane = state.Planes[planeIndex];
    var mbWidth = state.BlockWidth << state.BlockMaxDepth;
    var mbHeight = state.BlockHeight << state.BlockMaxDepth;
    var blockSize = SnowState.MbSize >> state.BlockMaxDepth;
    var blockW = planeIndex != 0 ? blockSize >> state.ChromaHShift : blockSize;
    var blockH = planeIndex != 0 ? blockSize >> state.ChromaVShift : blockSize;
    var obmc = SnowTables.Obmc(planeIndex != 0 ? state.BlockMaxDepth + state.ChromaHShift : state.BlockMaxDepth);
    var obmcStride = planeIndex != 0 ? (2 * blockSize) >> state.ChromaHShift : 2 * blockSize;

    for (var mbY = 0; mbY <= mbHeight; ++mbY)
      for (var mbX = 0; mbX <= mbWidth; ++mbX)
        _AddBlock(state, planeIndex, plane, prediction, obmc, obmcStride, blockW * mbX - blockW / 2, blockH * mbY - blockH / 2,
          blockW, blockH, mbX - 1, mbY - 1, scratch);
  }

  private static void _AddBlock(
    SnowState state, int planeIndex, SnowPlaneParameters plane, int[] prediction, ReadOnlySpan<byte> obmc, int obmcStride,
    int srcX, int srcY, int bw, int bh, int bx, int by, Scratch scratch) {
    var w = plane.Width;
    var h = plane.Height;
    var bWidth = state.BlockWidth << state.BlockMaxDepth;
    var bHeight = state.BlockHeight << state.BlockMaxDepth;
    var obmcAt = 0;

    var lt = bx + by * bWidth;
    var rt = lt + 1;
    var lb = lt + bWidth;
    var rb = lb + 1;

    if (bx < 0) {
      lt = rt;
      lb = rb;
    } else if (bx + 1 >= bWidth) {
      rt = lt;
      rb = lb;
    }

    if (by < 0) {
      lt = lb;
      rt = rb;
    } else if (by + 1 >= bHeight) {
      lb = lt;
      rb = rt;
    }

    if (srcX < 0) {
      obmcAt -= srcX;
      bw += srcX;
      srcX = 0;
    }

    if (srcX + bw > w)
      bw = w - srcX;

    if (srcY < 0) {
      obmcAt -= srcY * obmcStride;
      bh += srcY;
      srcY = 0;
    }

    if (srcY + bh > h)
      bh = h - srcY;

    if (bw <= 0 || bh <= 0)
      return;

    var blocks = state.Blocks;
    var block0 = scratch.Blocks[0];
    _PredictBlock(state, planeIndex, block0, srcX, srcY, bw, bh, blocks[lt], w, h, scratch);

    var block1 = scratch.Blocks[1];
    if (SnowBlockNode.Same(blocks[lt], blocks[rt]))
      block1 = block0;
    else
      _PredictBlock(state, planeIndex, block1, srcX, srcY, bw, bh, blocks[rt], w, h, scratch);

    var block2 = scratch.Blocks[2];
    if (SnowBlockNode.Same(blocks[lt], blocks[lb]))
      block2 = block0;
    else if (SnowBlockNode.Same(blocks[rt], blocks[lb]))
      block2 = block1;
    else
      _PredictBlock(state, planeIndex, block2, srcX, srcY, bw, bh, blocks[lb], w, h, scratch);

    var block3 = scratch.Blocks[3];
    if (SnowBlockNode.Same(blocks[lt], blocks[rb]))
      block3 = block0;
    else if (SnowBlockNode.Same(blocks[rt], blocks[rb]))
      block3 = block1;
    else if (SnowBlockNode.Same(blocks[lb], blocks[rb]))
      block3 = block2;
    else
      _PredictBlock(state, planeIndex, block3, srcX, srcY, bw, bh, blocks[rb], w, h, scratch);

    var half = obmcStride >> 1;
    for (var y = 0; y < bh; ++y) {
      var obmc1 = obmcAt + y * obmcStride;
      var obmc2 = obmc1 + half;
      var obmc3 = obmc1 + obmcStride * half;
      var obmc4 = obmc3 + half;
      var row = (srcY + y) * w + srcX;
      for (var x = 0; x < bw; ++x) {
        var at = x + y * 32;
        var v = obmc[obmc1 + x] * block3[at]
                + obmc[obmc2 + x] * block2[at]
                + obmc[obmc3 + x] * block1[at]
                + obmc[obmc4 + x] * block0[at];
        prediction[row + x] = v >> (_LOG2_OBMC_MAX - SnowState.FracBits);
      }
    }
  }

  /// <summary>Predicts one block's pixels into a 32-wide scratch (FFmpeg's <c>ff_snow_pred_block</c>).</summary>
  private static void _PredictBlock(
    SnowState state, int planeIndex, byte[] dst, int sx, int sy, int bw, int bh, in SnowBlockNode block, int w, int h, Scratch scratch) {
    if ((block.Type & SnowBlockNode.Intra) != 0) {
      var color = block.Color(planeIndex);
      for (var y = 0; y < bh; ++y)
        dst.AsSpan(y * 32, bw).Fill(color);
      return;
    }

    var reference = state.References[block.Ref]
                    ?? throw new InvalidOperationException("An inter block points at a reference picture the stream has not decoded.");
    var source = reference.Planes[planeIndex];
    var scale = planeIndex != 0 ? (2 * state.MvScale) >> state.ChromaHShift : 2 * state.MvScale;
    var mx = block.Mx * scale;
    var my = block.My * scale;
    var dx = mx & 15;
    var dy = my & 15;
    sx += (mx >> 4) - (_HTAPS_MAX / 2 - 1);
    sy += (my >> 4) - (_HTAPS_MAX / 2 - 1);

    // The window the filters read, with the reference's edges repeated outside it.
    var windowStride = 32 + _HTAPS_MAX;
    var window = scratch.Window;
    for (var y = 0; y < bh + _HTAPS_MAX - 1; ++y) {
      var row = Math.Clamp(sy + y, 0, h - 1) * w;
      for (var x = 0; x < bw + _HTAPS_MAX - 1; ++x)
        window[y * windowStride + x] = source[row + Math.Clamp(sx + x, 0, w - 1)];
    }

    _McBlock(state.Planes[planeIndex], dst, window, windowStride, bw, bh, dx, dy, scratch);
  }

  /// <summary>FFmpeg's <c>mc_block</c>: sub-pixel interpolation of one block from its window.</summary>
  private static void _McBlock(SnowPlaneParameters p, byte[] dst, byte[] src, int stride, int bw, int bh, int dx, int dy, Scratch scratch) {
    var brane = _BRANE[dx + 16 * dy];
    var r = brane & 15;
    var l = brane >> 4;
    var needs = _NEEDS[l] | _NEEDS[r];
    if (!p.DiagMc)
      needs = 15;

    var tmpI = scratch.Intermediate;
    var horizontal = scratch.Horizontal;
    var vertical = scratch.Vertical;
    var diagonal = scratch.Diagonal;
    var c0 = p.HCoeff[0];
    var c1 = p.HCoeff[1];
    var c2 = p.HCoeff[2];
    var c3 = p.HCoeff[3];
    var fast = p.FastMc;

    if ((needs & 5) != 0)
      for (var y = 0; y < bh + _HTAPS_MAX - 1; ++y)
        for (var x = 0; x < bw; ++x) {
          var s = y * stride + x;
          int am;
          if (fast) {
            am = 20 * (src[s + 3] + src[s + 4]) - 5 * (src[s + 2] + src[s + 5]) + (src[s + 1] + src[s + 6]);
            tmpI[y * 64 + x] = (short)am;
            am = (am + 16) >> 5;
          } else {
            am = c0 * (src[s + 3] + src[s + 4]) + c1 * (src[s + 2] + src[s + 5]) + c2 * (src[s + 1] + src[s + 6]) + c3 * (src[s] + src[s + 7]);
            tmpI[y * 64 + x] = (short)am;
            am = (am + 32) >> 6;
          }

          horizontal[y * 64 + x] = _Clip(am);
        }

    // From here the window is addressed from its fourth column, as FFmpeg's src pointer is.
    const int columnOffset = _HTAPS_MAX / 2 - 1;

    if ((needs & 2) != 0)
      for (var y = 0; y < bh; ++y)
        for (var x = 0; x < bw + 1; ++x) {
          var s = y * stride + x + columnOffset;
          int am;
          if (fast)
            am = (20 * (src[s + 3 * stride] + src[s + 4 * stride]) - 5 * (src[s + 2 * stride] + src[s + 5 * stride])
                  + (src[s + stride] + src[s + 6 * stride]) + 16) >> 5;
          else
            am = (c0 * (src[s + 3 * stride] + src[s + 4 * stride]) + c1 * (src[s + 2 * stride] + src[s + 5 * stride])
                  + c2 * (src[s + stride] + src[s + 6 * stride]) + c3 * (src[s] + src[s + 7 * stride]) + 32) >> 6;

          vertical[y * 64 + x] = _Clip(am);
        }

    if ((needs & 4) != 0)
      for (var y = 0; y < bh; ++y)
        for (var x = 0; x < bw; ++x) {
          var t = y * 64 + x;
          int am;
          if (fast)
            am = (20 * (tmpI[t + 3 * 64] + tmpI[t + 4 * 64]) - 5 * (tmpI[t + 2 * 64] + tmpI[t + 5 * 64])
                  + (tmpI[t + 64] + tmpI[t + 6 * 64]) + 512) >> 10;
          else
            am = (c0 * (tmpI[t + 3 * 64] + tmpI[t + 4 * 64]) + c1 * (tmpI[t + 2 * 64] + tmpI[t + 5 * 64])
                  + c2 * (tmpI[t + 64] + tmpI[t + 6 * 64]) + c3 * (tmpI[t] + tmpI[t + 7 * 64]) + 2048) >> 12;

          diagonal[y * 64 + x] = _Clip(am);
        }

    // The eleven sources FFmpeg's hpel[] names: full pixel, horizontal half, vertical half and
    // diagonal half, and their neighbours one to the right and one down.
    var origin = columnOffset + columnOffset * stride;

    int Sample(int index, int x, int y) => index switch {
      0 => src[origin + y * stride + x],
      1 => horizontal[(y + columnOffset) * 64 + x],
      2 => src[origin + y * stride + x + 1],
      4 => vertical[y * 64 + x],
      5 => diagonal[y * 64 + x],
      6 => vertical[y * 64 + x + 1],
      8 => src[origin + (y + 1) * stride + x],
      9 => horizontal[(y + 1 + columnOffset) * 64 + x],
      10 => src[origin + (y + 1) * stride + x + 1],
      _ => throw new InvalidOperationException($"Snow's motion compensation has no source {index}."),
    };

    if (needs == 15) {
      var dxy = dx / 8 + dy / 8 * 4;
      var fx = dx & 7;
      var fy = dy & 7;
      for (var y = 0; y < bh; ++y)
        for (var x = 0; x < bw; ++x)
          dst[y * 32 + x] = (byte)(((8 - fx) * (8 - fy) * Sample(dxy, x, y) + fx * (8 - fy) * Sample(dxy + 1, x, y)
                                    + (8 - fx) * fy * Sample(dxy + 4, x, y) + fx * fy * Sample(dxy + 5, x, y) + 32) >> 6);
      return;
    }

    var a = _WEIGHT[(dx & 7) + 8 * (dy & 7)];
    var b = 8 - a;
    for (var y = 0; y < bh; ++y)
      for (var x = 0; x < bw; ++x)
        dst[y * 32 + x] = (byte)((a * Sample(l, x, y) + b * Sample(r, x, y) + 4) >> 3);
  }
}
