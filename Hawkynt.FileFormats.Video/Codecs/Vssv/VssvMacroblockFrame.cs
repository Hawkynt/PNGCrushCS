using System;
using System.IO;

namespace FileFormat.Codecs.Vssv;

/// <summary>Decodes a range-coded macroblock frame: a predicted frame, or an intra frame of a DCT-intra sequence (SPEC.md §3).</summary>
internal static class VssvMacroblockFrame {

  internal const int LumaSet = 1;
  internal const int ChromaSet = 0;
  internal const int IntraPatternSet = 0;
  internal const int InterPatternSet = 1;

  /// <summary>Decodes one frame; <paramref name="reference"/> is null for an intra frame.</summary>
  internal static VssvPicture Decode(ReadOnlySpan<byte> data, VssvModels models, VssvPicture? reference, int width, int height,
    int quantiser, int enabledPartitions) {
    if (quantiser > VssvTables.LargestQuantiser)
      throw new NotSupportedException(
        $"VSSV macroblock quantiser {quantiser} is beyond the {VssvTables.LargestQuantiser} the dequantiser tables reach.");

    var current = new VssvPicture(width, height);
    var chromaWidth = width / 2;
    var chromaHeight = height / 2;
    var fieldWidth = width / 4;
    var field = new (int X, int Y)[fieldWidth * (height / 4)];
    var decoder = new VssvRangeDecoder(data);

    var predictedLuma = new int[256];
    var predictedCb = new int[64];
    var predictedCr = new int[64];
    Span<int> levels = stackalloc int[64];
    Span<int> residual = stackalloc int[64];
    Span<int> top = stackalloc int[16];
    Span<int> left = stackalloc int[16];
    Span<int> vectorDifferences = stackalloc int[32];

    for (var mby = 0; mby < height / 16; ++mby)
      for (var mbx = 0; mbx < width / 16; ++mbx) {
        var x = mbx * 16;
        var y = mby * 16;
        if (reference != null && decoder.Decode(models.Skip) != 0) {
          var kind = decoder.Decode(models.SkipKind);
          if (kind != 0)
            throw new NotSupportedException($"VSSV skipped-macroblock kind {kind} is not implemented.");
          for (var j = 0; j < 16; ++j)
            Array.Copy(reference.Luma, (y + j) * width + x, current.Luma, (y + j) * width + x, 16);
          for (var j = 0; j < 8; ++j) {
            var o = (y / 2 + j) * chromaWidth + x / 2;
            Array.Copy(reference.Cb, o, current.Cb, o, 8);
            Array.Copy(reference.Cr, o, current.Cr, o, 8);
          }
          continue;
        }

        int pattern;
        if (reference == null || decoder.Decode(models.Intra) != 0) {
          var mode = decoder.Decode(models.IntraMode);
          pattern = DecodePattern(ref decoder, models, IntraPatternSet);
          VssvPrediction.Edges(current.Luma, width, x, y, 16, top, left);
          VssvPrediction.Intra(mode, top, left, 16, predictedLuma);
          VssvPrediction.Edges(current.Cb, chromaWidth, x / 2, y / 2, 8, top, left);
          VssvPrediction.Intra(mode, top, left, 8, predictedCb);
          VssvPrediction.Edges(current.Cr, chromaWidth, x / 2, y / 2, 8, top, left);
          VssvPrediction.Intra(mode, top, left, 8, predictedCr);
        } else {
          var mode = enabledPartitions >= 2 ? decoder.Decode(models.Partition) : 0;
          pattern = DecodePattern(ref decoder, models, InterPatternSet);
          var (blockWidth, blockHeight) = VssvPrediction.Partitions[mode];
          var blocks = (16 / blockWidth) * (16 / blockHeight);
          for (var k = 0; k < blocks; ++k) {
            vectorDifferences[2 * k] = DecodeVector(ref decoder, models, 0) * 2;
            vectorDifferences[2 * k + 1] = DecodeVector(ref decoder, models, 1) * 2;
          }

          for (var k = 0; k < blocks; ++k) {
            var bx = (k % (16 / blockWidth)) * blockWidth;
            var by = (k / (16 / blockWidth)) * blockHeight;
            var gx = (x + bx) >> 2;
            var gy = (y + by) >> 2;
            var predictor = VssvPrediction.PredictVector(field, fieldWidth, gx, gy, blockWidth >> 2, VssvPrediction.Selector(k, mode));
            var vector = (X: predictor.X + vectorDifferences[2 * k], Y: predictor.Y + vectorDifferences[2 * k + 1]);
            for (var j = 0; j < blockHeight >> 2; ++j)
              for (var i = 0; i < blockWidth >> 2; ++i)
                field[(gy + j) * fieldWidth + gx + i] = vector;

            var hx = ((x + bx) * 4 + vector.X) >> 1;
            var hy = ((y + by) * 4 + vector.Y) >> 1;
            VssvPrediction.CompensateLuma(reference.Luma, width, height, hx, hy, blockWidth, blockHeight,
              predictedLuma, by * 16 + bx, 16);
            VssvPrediction.CompensateChroma(reference.Cb, chromaWidth, chromaHeight, hx, hy, blockWidth >> 1, blockHeight >> 1,
              predictedCb, (by >> 1) * 8 + (bx >> 1), 8);
            VssvPrediction.CompensateChroma(reference.Cr, chromaWidth, chromaHeight, hx, hy, blockWidth >> 1, blockHeight >> 1,
              predictedCr, (by >> 1) * 8 + (bx >> 1), 8);
          }
        }

        for (var k = 0; k < 4; ++k) {
          if ((pattern >> k & 1) == 0)
            continue;
          VssvResidual.Decode(ref decoder, models, LumaSet, 8, levels);
          VssvResidual.Reconstruct(levels, 8, quantiser, residual);
          AddResidual(predictedLuma, 16, (k & 1) * 8, (k >> 1) * 8, residual, 8);
        }

        if ((pattern & 16) != 0)
          for (var k = 0; k < 4; ++k) {
            VssvResidual.Decode(ref decoder, models, ChromaSet, 4, levels);
            VssvResidual.Reconstruct(levels, 4, quantiser, residual);
            AddResidual(predictedCb, 8, (k & 1) * 4, (k >> 1) * 4, residual, 4);
          }
        if ((pattern & 32) != 0)
          for (var k = 0; k < 4; ++k) {
            VssvResidual.Decode(ref decoder, models, ChromaSet, 4, levels);
            VssvResidual.Reconstruct(levels, 4, quantiser, residual);
            AddResidual(predictedCr, 8, (k & 1) * 4, (k >> 1) * 4, residual, 4);
          }

        Store(current, x, y, predictedLuma, predictedCb, predictedCr);
      }

    return current;
  }

  /// <summary>The six-bit coded block pattern: four luma blocks, then Cb and Cr, each bit's model chosen by the ones set so far.</summary>
  internal static int DecodePattern(ref VssvRangeDecoder decoder, VssvModels models, int set) {
    var m = models.Pattern[set];
    var b0 = decoder.Decode(m[0]);
    var b1 = decoder.Decode(m[1 + b0]);
    var n = b0 + b1;
    var b2 = decoder.Decode(m[3 + n]);
    n += b2;
    var b3 = decoder.Decode(m[6 + n]);
    n += b3;
    var bu = decoder.Decode(m[10 + n]);
    n += bu;
    var bv = decoder.Decode(m[15 + n]);
    return b0 | b1 << 1 | b2 << 2 | b3 << 3 | bu << 4 | bv << 5;
  }

  internal static void EncodePattern(VssvRangeEncoder encoder, VssvModels models, int set, int pattern) {
    var m = models.Pattern[set];
    var b0 = pattern & 1;
    encoder.Encode(m[0], b0);
    encoder.Encode(m[1 + b0], pattern >> 1 & 1);
    var n = b0 + (pattern >> 1 & 1);
    encoder.Encode(m[3 + n], pattern >> 2 & 1);
    n += pattern >> 2 & 1;
    encoder.Encode(m[6 + n], pattern >> 3 & 1);
    n += pattern >> 3 & 1;
    encoder.Encode(m[10 + n], pattern >> 4 & 1);
    n += pattern >> 4 & 1;
    encoder.Encode(m[15 + n], pattern >> 5 & 1);
  }

  /// <summary>One motion vector difference component, in half-pel units.</summary>
  internal static int DecodeVector(ref VssvRangeDecoder decoder, VssvModels models, int component) {
    var size = decoder.Decode(models.VectorClass[component]);
    if (size == 0)
      return 0;
    var positive = decoder.Decode(models.VectorSign[component]) != 0;
    var bits = size - 1;
    var magnitude = bits == 0 ? 1 : (1 << bits) + decoder.DecodeBits(bits);
    return positive ? magnitude : -magnitude;
  }

  internal static void EncodeVector(VssvRangeEncoder encoder, VssvModels models, int component, int value) {
    if (value == 0) {
      encoder.Encode(models.VectorClass[component], 0);
      return;
    }
    var magnitude = Math.Abs(value);
    var bits = 31 - int.LeadingZeroCount(magnitude);
    encoder.Encode(models.VectorClass[component], bits + 1);
    encoder.Encode(models.VectorSign[component], value > 0 ? 1 : 0);
    if (bits != 0)
      encoder.EncodeBits(magnitude - (1 << bits), bits);
  }

  internal static void AddResidual(int[] prediction, int pitch, int x0, int y0, ReadOnlySpan<int> residual, int n) {
    for (var j = 0; j < n; ++j)
      for (var i = 0; i < n; ++i)
        prediction[(y0 + j) * pitch + x0 + i] += residual[j * n + i];
  }

  /// <summary>Writes a reconstructed macroblock, clamped to eight bits, into the picture.</summary>
  internal static void Store(VssvPicture picture, int x, int y, int[] luma, int[] cb, int[] cr) {
    for (var j = 0; j < 16; ++j)
      for (var i = 0; i < 16; ++i)
        picture.Luma[(y + j) * picture.Width + x + i] = VssvPicture.Clamp(luma[j * 16 + i]);
    for (var j = 0; j < 8; ++j)
      for (var i = 0; i < 8; ++i) {
        var o = (y / 2 + j) * picture.ChromaWidth + x / 2 + i;
        picture.Cb[o] = VssvPicture.Clamp(cb[j * 8 + i]);
        picture.Cr[o] = VssvPicture.Clamp(cr[j * 8 + i]);
      }
  }
}
