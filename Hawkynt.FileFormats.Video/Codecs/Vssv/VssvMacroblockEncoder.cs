using System;

namespace FileFormat.Codecs.Vssv;

/// <summary>
/// Codes one picture as a macroblock frame: every macroblock spatially predicted in an intra frame;
/// in a predicted frame, a 16x16 motion search on the frame before, with the best spatial
/// prediction taken instead where it is clearly better, and a skip where nothing is left to code.
/// </summary>
internal static class VssvMacroblockEncoder {

  /// <summary>How far the motion search reaches either way from each centre, in quarter pels (whole half-pel steps).</summary>
  private const int _SEARCH_REACH = 6;

  /// <summary>What a spatial prediction has to beat the motion prediction's cost by before it is chosen.</summary>
  private const int _INTRA_MARGIN = 256;

  /// <summary>The largest magnitude the level coding can state.</summary>
  private const int _LARGEST_LEVEL = VssvTables.LargestMagnitude;

  private static readonly double[] _Basis8 = _Basis(8);
  private static readonly double[] _Basis4 = _Basis(4);

  /// <summary>The orthonormal DCT-II basis, row u holding frequency u.</summary>
  private static double[] _Basis(int n) {
    var basis = new double[n * n];
    for (var u = 0; u < n; ++u)
      for (var x = 0; x < n; ++x)
        basis[u * n + x] = (u == 0 ? Math.Sqrt(1.0 / n) : Math.Sqrt(2.0 / n)) * Math.Cos((2 * x + 1) * u * Math.PI / (2 * n));
    return basis;
  }

  /// <summary>Converts a top-down RGB24 picture to a padded 4:2:0 picture with the BT.601 studio-range matrix, edges replicated.</summary>
  internal static VssvPicture FromRgb24(ReadOnlySpan<byte> rgb, int width, int height, int paddedWidth, int paddedHeight) {
    var picture = new VssvPicture(paddedWidth, paddedHeight);
    var u = new double[paddedWidth * paddedHeight];
    var v = new double[paddedWidth * paddedHeight];
    for (var y = 0; y < paddedHeight; ++y) {
      var row = Math.Min(y, height - 1) * width;
      for (var x = 0; x < paddedWidth; ++x) {
        var o = (row + Math.Min(x, width - 1)) * 3;
        double r = rgb[o], g = rgb[o + 1], b = rgb[o + 2];
        var luma = 16 + 0.2568 * r + 0.5041 * g + 0.0979 * b;
        u[y * paddedWidth + x] = 128 - 0.1482 * r - 0.2910 * g + 0.4392 * b;
        v[y * paddedWidth + x] = 128 + 0.4392 * r - 0.3678 * g - 0.0714 * b;
        picture.Luma[y * paddedWidth + x] = VssvPicture.Clamp((int)(luma + 0.5));
      }
    }

    var chromaWidth = paddedWidth / 2;
    for (var y = 0; y < paddedHeight / 2; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        var i = 2 * y * paddedWidth + 2 * x;
        var cb = (u[i] + u[i + 1] + u[i + paddedWidth] + u[i + paddedWidth + 1]) / 4;
        var cr = (v[i] + v[i + 1] + v[i + paddedWidth] + v[i + paddedWidth + 1]) / 4;
        picture.Cb[y * chromaWidth + x] = VssvPicture.Clamp((int)(cb + 0.5));
        picture.Cr[y * chromaWidth + x] = VssvPicture.Clamp((int)(cr + 0.5));
      }
    return picture;
  }

  /// <summary>Codes <paramref name="source"/>; a null <paramref name="reference"/> makes it an intra frame. Returns the data and the reconstruction.</summary>
  internal static (byte[] Data, VssvPicture Reconstruction) Encode(VssvPicture source, VssvModels models, VssvPicture? reference, int quantiser) {
    var width = source.Width;
    var height = source.Height;
    var chromaWidth = width / 2;
    var chromaHeight = height / 2;
    var current = new VssvPicture(width, height);
    var encoder = new VssvRangeEncoder();
    var fieldWidth = width / 4;
    var field = new (int X, int Y)[fieldWidth * (height / 4)];

    var sourceBlock = new Macroblock();
    var intra = new Macroblock();
    var candidate = new Macroblock();
    var motion = new Macroblock();
    var intraLevels = new Levels();
    var motionLevels = new Levels();
    var top = new int[16];
    var left = new int[16];

    for (var mby = 0; mby < height / 16; ++mby)
      for (var mbx = 0; mbx < width / 16; ++mbx) {
        var x = mbx * 16;
        var y = mby * 16;
        sourceBlock.Load(source, x, y);

        // The spatial candidate: the mode with the least absolute difference over all three planes.
        var intraCost = int.MaxValue;
        var intraMode = 0;
        for (var mode = 0; mode < 8; ++mode) {
          VssvPrediction.Edges(current.Luma, width, x, y, 16, top, left);
          VssvPrediction.Intra(mode, top, left, 16, candidate.Luma);
          VssvPrediction.Edges(current.Cb, chromaWidth, x / 2, y / 2, 8, top, left);
          VssvPrediction.Intra(mode, top, left, 8, candidate.Cb);
          VssvPrediction.Edges(current.Cr, chromaWidth, x / 2, y / 2, 8, top, left);
          VssvPrediction.Intra(mode, top, left, 8, candidate.Cr);
          var cost = sourceBlock.Difference(candidate);
          if (cost < intraCost) {
            intraCost = cost;
            intraMode = mode;
            intra.CopyFrom(candidate);
          }
        }

        if (reference == null) {
          encoder.Encode(models.IntraMode, intraMode);
          var pattern = _Quantise(sourceBlock, intra, quantiser, intraLevels);
          VssvMacroblockFrame.EncodePattern(encoder, models, VssvMacroblockFrame.IntraPatternSet, pattern);
          _EmitLevels(encoder, models, pattern, intraLevels);
          VssvMacroblockFrame.Store(current, x, y, intra.Luma, intra.Cb, intra.Cr);
          continue;
        }

        var gx = x >> 2;
        var gy = y >> 2;
        var predictor = VssvPrediction.PredictVector(field, fieldWidth, gx, gy, 4, VssvPrediction.Median);
        var bestCost = int.MaxValue;
        var best = (X: 0, Y: 0);
        for (var dy = -_SEARCH_REACH; dy <= _SEARCH_REACH; dy += 2)
          for (var dx = -_SEARCH_REACH; dx <= _SEARCH_REACH; dx += 2)
            for (var centre = 0; centre < 2; ++centre) {
              var vector = centre == 0 ? (X: dx, Y: dy) : (X: predictor.X + dx, Y: predictor.Y + dy);
              VssvPrediction.CompensateLuma(reference.Luma, width, height, (x * 4 + vector.X) >> 1, (y * 4 + vector.Y) >> 1,
                16, 16, candidate.Luma, 0, 16);
              var cost = sourceBlock.LumaDifference(candidate)
                + 2 * (Math.Abs(vector.X - predictor.X) + Math.Abs(vector.Y - predictor.Y));
              if (cost < bestCost) {
                bestCost = cost;
                best = vector;
              }
            }

        var hx = (x * 4 + best.X) >> 1;
        var hy = (y * 4 + best.Y) >> 1;
        VssvPrediction.CompensateLuma(reference.Luma, width, height, hx, hy, 16, 16, motion.Luma, 0, 16);
        VssvPrediction.CompensateChroma(reference.Cb, chromaWidth, chromaHeight, hx, hy, 8, 8, motion.Cb, 0, 8);
        VssvPrediction.CompensateChroma(reference.Cr, chromaWidth, chromaHeight, hx, hy, 8, 8, motion.Cr, 0, 8);

        if (intraCost + _INTRA_MARGIN < bestCost) {
          encoder.Encode(models.Skip, 0);
          encoder.Encode(models.Intra, 1);
          encoder.Encode(models.IntraMode, intraMode);
          var pattern = _Quantise(sourceBlock, intra, quantiser, intraLevels);
          VssvMacroblockFrame.EncodePattern(encoder, models, VssvMacroblockFrame.IntraPatternSet, pattern);
          _EmitLevels(encoder, models, pattern, intraLevels);
          VssvMacroblockFrame.Store(current, x, y, intra.Luma, intra.Cb, intra.Cr);
          continue;
        }

        var unchanged = (int[])motion.Luma.Clone();
        var unchangedCb = (int[])motion.Cb.Clone();
        var unchangedCr = (int[])motion.Cr.Clone();
        var motionPattern = _Quantise(sourceBlock, motion, quantiser, motionLevels);
        if (motionPattern == 0 && best == (0, 0)) {
          encoder.Encode(models.Skip, 1);
          encoder.Encode(models.SkipKind, 0);
          VssvMacroblockFrame.Store(current, x, y, unchanged, unchangedCb, unchangedCr);
          continue;
        }

        encoder.Encode(models.Skip, 0);
        encoder.Encode(models.Intra, 0);
        VssvMacroblockFrame.EncodePattern(encoder, models, VssvMacroblockFrame.InterPatternSet, motionPattern);
        VssvMacroblockFrame.EncodeVector(encoder, models, 0, (best.X - predictor.X) / 2);
        VssvMacroblockFrame.EncodeVector(encoder, models, 1, (best.Y - predictor.Y) / 2);
        for (var j = 0; j < 4; ++j)
          for (var i = 0; i < 4; ++i)
            field[(gy + j) * fieldWidth + gx + i] = best;
        _EmitLevels(encoder, models, motionPattern, motionLevels);
        VssvMacroblockFrame.Store(current, x, y, motion.Luma, motion.Cb, motion.Cr);
      }

    return (encoder.Finish(), current);
  }

  /// <summary>
  /// Transforms and quantises the residual of <paramref name="source"/> against <paramref name="prediction"/>,
  /// adds the decoder's reconstruction of it to the prediction in place and returns the coded block pattern.
  /// </summary>
  private static int _Quantise(Macroblock source, Macroblock prediction, int quantiser, Levels levels) {
    var pattern = 0;
    Span<int> residual = stackalloc int[64];
    for (var k = 0; k < 4; ++k) {
      var ox = (k & 1) * 8;
      var oy = (k >> 1) * 8;
      for (var j = 0; j < 8; ++j)
        for (var i = 0; i < 8; ++i)
          residual[j * 8 + i] = source.Luma[(oy + j) * 16 + ox + i] - prediction.Luma[(oy + j) * 16 + ox + i];
      var block = levels.Luma[k];
      _Forward(residual, 8, quantiser, block);
      if (!_AnyNonZero(block))
        continue;
      pattern |= 1 << k;
      VssvResidual.Reconstruct(block, 8, quantiser, residual);
      VssvMacroblockFrame.AddResidual(prediction.Luma, 16, ox, oy, residual, 8);
    }

    for (var c = 0; c < 2; ++c) {
      var sourcePlane = c == 0 ? source.Cb : source.Cr;
      var predictedPlane = c == 0 ? prediction.Cb : prediction.Cr;
      var blocks = c == 0 ? levels.Cb : levels.Cr;
      var any = false;
      for (var k = 0; k < 4; ++k) {
        var ox = (k & 1) * 4;
        var oy = (k >> 1) * 4;
        for (var j = 0; j < 4; ++j)
          for (var i = 0; i < 4; ++i)
            residual[j * 4 + i] = sourcePlane[(oy + j) * 8 + ox + i] - predictedPlane[(oy + j) * 8 + ox + i];
        _Forward(residual[..16], 4, quantiser, blocks[k]);
        any |= _AnyNonZero(blocks[k]);
      }

      if (!any)
        continue;
      pattern |= 16 << c;
      for (var k = 0; k < 4; ++k) {
        VssvResidual.Reconstruct(blocks[k], 4, quantiser, residual);
        VssvMacroblockFrame.AddResidual(predictedPlane, 8, (k & 1) * 4, (k >> 1) * 4, residual, 4);
      }
    }

    return pattern;
  }

  private static bool _AnyNonZero(int[] block) {
    foreach (var level in block)
      if (level != 0)
        return true;
    return false;
  }

  /// <summary>The forward DCT of a residual, divided by the decoder's effective step and rounded slightly towards zero.</summary>
  private static void _Forward(ReadOnlySpan<int> residual, int n, int quantiser, int[] levels) {
    var basis = n == 8 ? _Basis8 : _Basis4;
    var step = (double)((1L << VssvTables.DequantiserShift[quantiser]) * VssvTables.DequantiserScale[quantiser]) / 1048576.0;
    Span<double> rows = stackalloc double[n * n];
    for (var y = 0; y < n; ++y)
      for (var u = 0; u < n; ++u) {
        var sum = 0.0;
        for (var x = 0; x < n; ++x)
          sum += basis[u * n + x] * residual[y * n + x];
        rows[y * n + u] = sum;
      }

    for (var v = 0; v < n; ++v)
      for (var u = 0; u < n; ++u) {
        var sum = 0.0;
        for (var y = 0; y < n; ++y)
          sum += basis[v * n + y] * rows[y * n + u];
        var c = sum / step;
        var magnitude = Math.Min((int)(Math.Abs(c) + 0.4), _LARGEST_LEVEL);
        levels[v * n + u] = c >= 0 ? magnitude : -magnitude;
      }
  }

  private static void _EmitLevels(VssvRangeEncoder encoder, VssvModels models, int pattern, Levels levels) {
    for (var k = 0; k < 4; ++k)
      if ((pattern >> k & 1) != 0)
        VssvResidual.Encode(encoder, models, VssvMacroblockFrame.LumaSet, 8, levels.Luma[k]);
    if ((pattern & 16) != 0)
      foreach (var block in levels.Cb)
        VssvResidual.Encode(encoder, models, VssvMacroblockFrame.ChromaSet, 4, block);
    if ((pattern & 32) != 0)
      foreach (var block in levels.Cr)
        VssvResidual.Encode(encoder, models, VssvMacroblockFrame.ChromaSet, 4, block);
  }

  /// <summary>The samples of one macroblock: 16x16 luma and two 8x8 chroma blocks.</summary>
  private sealed class Macroblock {
    internal readonly int[] Luma = new int[256];
    internal readonly int[] Cb = new int[64];
    internal readonly int[] Cr = new int[64];

    internal void Load(VssvPicture picture, int x, int y) {
      for (var j = 0; j < 16; ++j)
        for (var i = 0; i < 16; ++i)
          this.Luma[j * 16 + i] = picture.Luma[(y + j) * picture.Width + x + i];
      for (var j = 0; j < 8; ++j)
        for (var i = 0; i < 8; ++i) {
          var o = (y / 2 + j) * picture.ChromaWidth + x / 2 + i;
          this.Cb[j * 8 + i] = picture.Cb[o];
          this.Cr[j * 8 + i] = picture.Cr[o];
        }
    }

    internal void CopyFrom(Macroblock other) {
      other.Luma.CopyTo(this.Luma, 0);
      other.Cb.CopyTo(this.Cb, 0);
      other.Cr.CopyTo(this.Cr, 0);
    }

    internal int LumaDifference(Macroblock other) => _Difference(this.Luma, other.Luma);

    internal int Difference(Macroblock other)
      => _Difference(this.Luma, other.Luma) + _Difference(this.Cb, other.Cb) + _Difference(this.Cr, other.Cr);

    private static int _Difference(int[] a, int[] b) {
      var sum = 0;
      for (var i = 0; i < a.Length; ++i)
        sum += Math.Abs(a[i] - b[i]);
      return sum;
    }
  }

  /// <summary>The quantised levels of one macroblock, raster order per block.</summary>
  private sealed class Levels {
    internal readonly int[][] Luma = [new int[64], new int[64], new int[64], new int[64]];
    internal readonly int[][] Cb = [new int[16], new int[16], new int[16], new int[16]];
    internal readonly int[][] Cr = [new int[16], new int[16], new int[16], new int[16]];
  }
}
