using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>Codes the quantised coefficients of one partition with Lepton's model.</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>lepton_decoder.rs</c> and <c>lepton_encoder.rs</c>. Each
/// block is coded as: how many of its 49 interior coefficients are non-zero, those coefficients in
/// zigzag order with priors from the neighbours, the seven coefficients of each edge with priors
/// from an edge-continuity prediction, and finally the DC as a residual against a prediction made
/// from the pixels the AC alone produces.
/// </remarks>
internal static class LeptonCoefficientCoder {

  /// <summary>Decodes the block rows of luma rows [<paramref name="lumaStart"/>, <paramref name="lumaEnd"/>).</summary>
  /// <param name="onMcuRow">Called after each completed MCU row with the row and the images so far.</param>
  public static LeptonBlockImage[] DecodeRows(byte[] stream, LeptonJpegHeader header, LeptonQuantization[] quantization, LeptonTruncation truncation,
    int lumaStart, int lumaEnd, bool isLastPartition, LeptonFeatures features, Action<LeptonRowSpec, LeptonBlockImage[]>? onMcuRow) {
    var images = new LeptonBlockImage[header.ComponentCount];
    var lumaRows = header.Components[0].BlockRows;
    for (var i = 0; i < images.Length; ++i)
      images[i] = LeptonBlockImage.ForRows(header, i, lumaStart, isLastPartition ? lumaRows : lumaEnd);

    var context = new _Context(images);
    var model = new LeptonModel();
    var decoder = new LeptonBoolDecoder(stream);
    Span<short> block = stackalloc short[64];
    for (var index = 0; ; ++index) {
      var row = LeptonRowSpec.At(index, images, truncation.McuRows, truncation.CodedHeights);
      if (row.Done || (row.LumaY >= lumaEnd && !isLastPartition))
        break;
      if (row.Skip || row.LumaY < lumaStart)
        continue;

      var component = row.Component;
      var image = images[component];
      var (first, rest) = context.TakeRowNeighborhoods(component);
      var summaries = context.Summaries[component];
      for (var x = 0; x < image.BlockWidth; ++x) {
        var neighborhood = x == 0 ? first : rest;
        var position = row.CurrentY * image.BlockWidth + x;
        var (left, above) = _SummaryIndices(row.CurrentY, x, image.BlockWidth);
        var output = image.Append();
        summaries[left + 1] = _DecodeBlock(decoder, model, component, neighborhood, image, position,
          neighborhood.Left ? summaries[left] : default, neighborhood.Above ? summaries[above] : default,
          quantization[component], features, output);
        if (position + 1 >= truncation.CodedBlocks[component])
          break;
      }

      if (row.LastRowToCompleteMcu)
        onMcuRow?.Invoke(row, images);
    }

    return images;
  }

  /// <summary>Encodes the whole of <paramref name="images"/> as a single partition.</summary>
  public static byte[] EncodeAll(IReadOnlyList<LeptonBlockImage> images, LeptonJpegHeader header, LeptonQuantization[] quantization,
    LeptonTruncation truncation, LeptonFeatures features) {
    var context = new _Context(images);
    var model = new LeptonModel();
    var encoder = new LeptonBoolEncoder();
    for (var index = 0; ; ++index) {
      var row = LeptonRowSpec.At(index, images, truncation.McuRows, truncation.CodedHeights);
      if (row.Done)
        break;
      if (row.Skip)
        continue;

      var component = row.Component;
      var image = images[component];
      var (first, rest) = context.TakeRowNeighborhoods(component);
      var summaries = context.Summaries[component];
      for (var x = 0; x < image.BlockWidth; ++x) {
        var neighborhood = x == 0 ? first : rest;
        var position = row.CurrentY * image.BlockWidth + x;
        var (left, above) = _SummaryIndices(row.CurrentY, x, image.BlockWidth);
        summaries[left + 1] = _EncodeBlock(encoder, model, component, neighborhood, image, position,
          neighborhood.Left ? summaries[left] : default, neighborhood.Above ? summaries[above] : default,
          quantization[component], features);
        if (position + 1 >= truncation.CodedBlocks[component])
          break;
      }
    }

    return encoder.Finish();
  }

  /// <summary>Per component: whether its first row is still to come, and two rows of neighbour summaries.</summary>
  private sealed class _Context {
    private readonly bool[] _topRow;
    public readonly LeptonNeighborSummary[][] Summaries;

    public _Context(IReadOnlyList<LeptonBlockImage> images) {
      this._topRow = new bool[images.Count];
      this.Summaries = new LeptonNeighborSummary[images.Count][];
      for (var i = 0; i < images.Count; ++i) {
        this._topRow[i] = true;
        // One spare slot in front, so "left of column zero" never indexes before the array.
        this.Summaries[i] = new LeptonNeighborSummary[2 * images[i].BlockWidth + 1];
      }
    }

    public (LeptonNeighborhood First, LeptonNeighborhood Others) TakeRowNeighborhoods(int component) {
      if (!this._topRow[component])
        return (LeptonNeighborhood.AboveOnly, LeptonNeighborhood.Both);

      this._topRow[component] = false;
      return (LeptonNeighborhood.None, LeptonNeighborhood.LeftOnly);
    }
  }

  /// <summary>Summary slots (offset by the spare slot) of the left and above neighbours; the current block goes at left + 1.</summary>
  /// <remarks>Rows alternate between the two halves of the cache, so the row above is always the other half.</remarks>
  private static (int Left, int Above) _SummaryIndices(int y, int x, int width) {
    var current = (y & 1) != 0 ? width : 0;
    var above = (y & 1) != 0 ? 0 : width;
    return (current + x, above + x + 1);
  }

  private static LeptonNeighborSummary _DecodeBlock(LeptonBoolDecoder decoder, LeptonModel model, int component, LeptonNeighborhood neighborhood,
    LeptonBlockImage image, int position, in LeptonNeighborSummary left, in LeptonNeighborSummary above, LeptonQuantization quantization,
    LeptonFeatures features, Span<short> output) {
    var colorModel = model.ForComponent(component);
    var nonZeros = colorModel.ReadNonZeros7x7(decoder, LeptonPredictor.NonZeros7x7ContextBin(neighborhood, left, above));
    if (nonZeros > 49)
      throw new InvalidDataException("Lepton block claims more than 49 interior coefficients.");

    Span<int> raster = stackalloc int[64];
    raster.Clear();
    var endX = 0;
    var endY = 0;
    var remaining = nonZeros;
    if (remaining > 0) {
      Span<ushort> priors = stackalloc ushort[64];
      _InteriorPriors(neighborhood, image, position, priors);
      var bin = LeptonTables.NonZeroToBin7x7[remaining];
      for (var zig = 0; zig < 49; ++zig) {
        var coordinate = LeptonTables.Unzigzag49Transposed[zig];
        var value = colorModel.ReadInterior(decoder, zig, bin, LeptonTables.BitLength(priors[coordinate]));
        if (value == 0)
          continue;

        endX = Math.Max(endX, coordinate >> 3);
        endY = Math.Max(endY, coordinate & 7);
        output[coordinate] = value;
        raster[coordinate] = value * quantization.Transposed[coordinate];
        if (--remaining == 0)
          break;
        bin = LeptonTables.NonZeroToBin7x7[remaining];
      }
    }

    if (remaining > 0)
      throw new InvalidDataException("Lepton block ends before all its interior coefficients.");

    LeptonPredictor.PredictCurrentEdges(above, left, raster, out var horizontalPrediction, out var verticalPrediction);
    var nonZerosBin = (nonZeros + 3) / 7;
    _DecodeEdge(decoder, colorModel, neighborhood, quantization, true, horizontalPrediction, nonZerosBin, endX, output, raster);
    _DecodeEdge(decoder, colorModel, neighborhood, quantization, false, verticalPrediction, nonZerosBin, endY, output, raster);
    LeptonPredictor.PredictNextEdges(raster, out var nextHorizontal, out var nextVertical);

    var q0 = quantization.Raster[0];
    var prediction = LeptonPredictor.PredictDc(neighborhood, raster, q0, left, above, features.SixteenBitAdvancedPredict, features.SixteenBitDcEstimate);
    var residual = model.ReadDc(decoder, component, prediction.Uncertainty, prediction.Uncertainty2);
    output[0] = (short)LeptonPredictor.PredictOrUnpredictDc(residual, true, prediction.PredictedDc);
    return LeptonPredictor.Summarize(prediction, output[0] * q0, (byte)nonZeros, nextHorizontal, nextVertical);
  }

  private static void _DecodeEdge(LeptonBoolDecoder decoder, LeptonColorModel colorModel, LeptonNeighborhood neighborhood, LeptonQuantization quantization,
    bool horizontal, in LeptonLanes32 prediction, int nonZerosBin, int estimatedEnd, Span<short> output, Span<int> raster) {
    var count = colorModel.ReadNonZerosEdge(decoder, horizontal, estimatedEnd, nonZerosBin);
    var step = horizontal ? 8 : 1;
    var zig15 = horizontal ? 0 : 7;
    var coordinate = step;
    for (var lane = 0; lane < 7 && count > 0; ++lane, coordinate += step, ++zig15) {
      var prior = LeptonPredictor.EdgePrior(neighborhood, horizontal, quantization, coordinate, prediction);
      var value = colorModel.ReadEdge(decoder, quantization, zig15, count, prior);
      if (value == 0)
        continue;

      --count;
      output[coordinate] = value;
      raster[coordinate] = value * quantization.Transposed[coordinate];
    }

    if (count != 0)
      throw new InvalidDataException("Lepton block edge ends before all its coefficients.");
  }

  private static LeptonNeighborSummary _EncodeBlock(LeptonBoolEncoder encoder, LeptonModel model, int component, LeptonNeighborhood neighborhood,
    LeptonBlockImage image, int position, in LeptonNeighborSummary left, in LeptonNeighborSummary above, LeptonQuantization quantization,
    LeptonFeatures features) {
    var block = image.Block(position);
    var colorModel = model.ForComponent(component);
    var nonZeros = 0;
    for (var x = 1; x < 8; ++x)
      for (var y = 1; y < 8; ++y)
        if (block[x * 8 + y] != 0)
          ++nonZeros;

    colorModel.WriteNonZeros7x7(encoder, LeptonPredictor.NonZeros7x7ContextBin(neighborhood, left, above), nonZeros);
    var endX = 0;
    var endY = 0;
    var remaining = nonZeros;
    if (remaining > 0) {
      Span<ushort> priors = stackalloc ushort[64];
      _InteriorPriors(neighborhood, image, position, priors);
      var bin = LeptonTables.NonZeroToBin7x7[remaining];
      for (var zig = 0; zig < 49; ++zig) {
        var coordinate = LeptonTables.Unzigzag49Transposed[zig];
        var value = block[coordinate];
        colorModel.WriteInterior(encoder, value, zig, bin, LeptonTables.BitLength(priors[coordinate]));
        if (value == 0)
          continue;

        endX = Math.Max(endX, coordinate >> 3);
        endY = Math.Max(endY, coordinate & 7);
        if (--remaining == 0)
          break;
        bin = LeptonTables.NonZeroToBin7x7[remaining];
      }
    }

    Span<int> raster = stackalloc int[64];
    raster[0] = 0;
    for (var i = 1; i < 64; ++i)
      raster[i] = block[i] * quantization.Transposed[i];

    LeptonPredictor.PredictCurrentEdges(above, left, raster, out var horizontalPrediction, out var verticalPrediction);
    var nonZerosBin = (nonZeros + 3) / 7;
    _EncodeEdge(encoder, colorModel, neighborhood, quantization, true, horizontalPrediction, nonZerosBin, endX, block);
    _EncodeEdge(encoder, colorModel, neighborhood, quantization, false, verticalPrediction, nonZerosBin, endY, block);
    LeptonPredictor.PredictNextEdges(raster, out var nextHorizontal, out var nextVertical);

    var q0 = quantization.Raster[0];
    var prediction = LeptonPredictor.PredictDc(neighborhood, raster, q0, left, above, features.SixteenBitAdvancedPredict, features.SixteenBitDcEstimate);
    var residual = LeptonPredictor.PredictOrUnpredictDc(block[0], false, prediction.PredictedDc);
    if (block[0] != LeptonPredictor.PredictOrUnpredictDc((short)residual, true, prediction.PredictedDc))
      throw new NotSupportedException("Lepton cannot code this block's DC against its prediction.");

    model.WriteDc(encoder, component, (short)residual, prediction.Uncertainty, prediction.Uncertainty2);
    return LeptonPredictor.Summarize(prediction, block[0] * q0, (byte)nonZeros, nextHorizontal, nextVertical);
  }

  private static void _EncodeEdge(LeptonBoolEncoder encoder, LeptonColorModel colorModel, LeptonNeighborhood neighborhood, LeptonQuantization quantization,
    bool horizontal, in LeptonLanes32 prediction, int nonZerosBin, int estimatedEnd, ReadOnlySpan<short> block) {
    var step = horizontal ? 8 : 1;
    var count = 0;
    for (var i = 1; i < 8; ++i)
      if (block[i * step] != 0)
        ++count;

    colorModel.WriteNonZerosEdge(encoder, horizontal, estimatedEnd, nonZerosBin, count);
    var zig15 = horizontal ? 0 : 7;
    var coordinate = step;
    for (var lane = 0; lane < 7 && count > 0; ++lane, coordinate += step, ++zig15) {
      var prior = LeptonPredictor.EdgePrior(neighborhood, horizontal, quantization, coordinate, prediction);
      var value = block[coordinate];
      colorModel.WriteEdge(encoder, quantization, value, zig15, count, prior);
      if (value != 0)
        --count;
    }
  }

  private static void _InteriorPriors(LeptonNeighborhood neighborhood, LeptonBlockImage image, int position, Span<ushort> priors) {
    var width = image.BlockWidth;
    var left = neighborhood.Left ? image.Block(position - 1) : default;
    var above = neighborhood.Above ? image.Block(position - width) : default;
    var aboveLeft = neighborhood.All ? image.Block(position - width - 1) : default;
    LeptonPredictor.InteriorPriors(neighborhood, left, above, aboveLeft, priors);
  }
}
