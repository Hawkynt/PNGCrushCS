using System;
using FileFormat.Codecs.Vp3;
using FileFormat.Codecs.Vp9;

namespace FileFormat.Codecs.Vp5;

/// <summary>Progressive VP5 writer with fixed quantization and zero-vector reference prediction.</summary>
internal sealed class Vp5Encoder {
  private readonly int _width;
  private readonly int _height;
  private readonly int _quantizer;
  private readonly int _dequantDc;
  private readonly int _dequantAc;
  private readonly Vp5Decoder _decoder = new();
  private readonly Vp5Model _model = new();
  private readonly Vp5DcPredictor[] _above;
  private readonly Vp5DcPredictor[] _left = new Vp5DcPredictor[4];
  private readonly short[,] _previousDc = new short[3, 3];
  private readonly int[] _aboveIndex = new int[6];
  private readonly byte[,] _coefficientContexts = new byte[4, 64];
  private readonly byte[] _lastCoefficient = new byte[4];
  private Vp5Frame? _previous;
  private Vp5Frame? _golden;
  private Vp5MacroblockType _previousType;

  internal Vp5Encoder(int width, int height, int quantizer) {
    this._width = width;
    this._height = height;
    this._quantizer = quantizer;
    this._dequantDc = Vp5Tables.DcDequant[quantizer] << 2;
    this._dequantAc = Vp5Tables.AcDequant[quantizer] << 2;
    this._above = new Vp5DcPredictor[4 * width + 6];
  }

  internal byte[] Encode(Vp5Frame source, bool keyFrame) {
    var writer = new Vp9BoolEncoder();
    writer.WriteFlag(keyFrame ? 0 : 1);
    writer.WriteFlag(0);
    writer.WriteLiteral(6, this._quantizer);
    if (keyFrame) {
      writer.WriteLiteral(8, 0);
      writer.WriteLiteral(5, 5);
      writer.WriteLiteral(2, 0);
      writer.WriteFlag(0);
      writer.WriteLiteral(8, this._height);
      writer.WriteLiteral(8, this._width);
      writer.WriteLiteral(8, this._height);
      writer.WriteLiteral(8, this._width);
      writer.WriteLiteral(2, 0);
      this._InitializeDefaultModels();
      for (var plane = 0; plane < 2; ++plane)
      for (var node = 0; node < 11; ++node) {
        this._model.DcValue[plane, node] = 128;
        for (var type = 0; type < 3; ++type)
        for (var group = 0; group < 6; ++group)
          this._model.RunAcValue[plane, type, group, node] = 128;
      }
    } else {
      for (var context = 0; context < 3; ++context) {
        writer.WriteBool(174, 0);
        writer.WriteBool(254, 0);
      }
      this._ComputeTypeProbabilities();
      for (var component = 0; component < 2; ++component)
      for (var node = 0; node < 4; ++node)
        writer.WriteBool(Vp5Tables.VectorModelUpdate[component, node], 0);
      for (var component = 0; component < 2; ++component)
      for (var node = 4; node < 11; ++node)
        writer.WriteBool(Vp5Tables.VectorModelUpdate[component, node], 0);
    }
    for (var plane = 0; plane < 2; ++plane)
    for (var node = 0; node < 11; ++node)
      writer.WriteBool(Vp5Tables.DcCoefficientUpdate[plane, node], 0);
    for (var type = 0; type < 3; ++type)
    for (var plane = 0; plane < 2; ++plane)
    for (var group = 0; group < 6; ++group)
    for (var node = 0; node < 11; ++node)
      writer.WriteBool(Vp5Tables.RunAcCoefficientUpdate[type, plane, group, node], 0);
    this._ComputeCoefficientContexts();
    this._ResetDirectCurrentPrediction();
    this._previousType = Vp5MacroblockType.InterNoVectorPrevious;
    for (var row = 0; row < this._height; ++row) {
      for (var i = 0; i < this._left.Length; ++i)
        this._left[i] = new() { Reference = Vp5Reference.None };
      Array.Clear(this._coefficientContexts);
      this._lastCoefficient.AsSpan().Fill(24);
      this._ResetAboveIndices();
      for (var column = 0; column < this._width; ++column) {
        this._WriteMacroblock(writer, source, row, column, keyFrame);
        this._AdvanceAboveIndices();
      }
    }
    for (var i = 0; i < 32; ++i)
      writer.WriteFlag(0);
    var packet = writer.Finish();
    this._previous = this._decoder.Decode(packet);
    if (keyFrame) {
      this._golden ??= new(this._width, this._height);
      this._golden.CopyFrom(this._previous);
    }
    return packet;
  }

  private void _WriteMacroblock(Vp9BoolEncoder writer, Vp5Frame source, int row, int column, bool keyFrame) {
    var reference = Vp5Reference.Current;
    Vp5Frame? prediction = null;
    if (!keyFrame) {
      var previousCost = _Cost(source, this._previous!, row, column);
      var goldenCost = _Cost(source, this._golden!, row, column);
      reference = goldenCost < previousCost ? Vp5Reference.Golden : Vp5Reference.Previous;
      prediction = reference == Vp5Reference.Golden ? this._golden : this._previous;
      var mode = reference == Vp5Reference.Golden ? Vp5MacroblockType.InterNoVectorGolden : Vp5MacroblockType.InterNoVectorPrevious;
      if (_IntraCost(source, row, column) < Math.Min(previousCost, goldenCost)) {
        reference = Vp5Reference.Current;
        prediction = null;
        mode = Vp5MacroblockType.Intra;
      }
      // No nonzero motion candidates exist in this writer, hence context one.
      Span<byte> probabilities = stackalloc byte[10];
      for (var i = 0; i < 10; ++i)
        probabilities[i] = this._model.TypeProbabilities[1, (int)this._previousType, i];
      writer.WriteBool(probabilities[0], mode == this._previousType ? 1 : 0);
      if (mode != this._previousType)
        _WriteTree(writer, Vp5Tables.MacroblockTypeTree, probabilities, (int)mode);
      this._previousType = mode;
    }
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    Span<int> levels = stackalloc int[64];
    for (var block = 0; block < 6; ++block) {
      var plane = Vp5Tables.BlockToPlane[block];
      var scale = plane == 0 ? 16 : 8;
      var x = column * scale + (plane == 0 && block is 1 or 3 ? 8 : 0);
      var y = row * scale + (plane == 0 && block is 2 or 3 ? 8 : 0);
      var stride = source.PlaneWidth(plane);
      var pixels = source.Plane(plane);
      var predicted = prediction?.Plane(plane);
      for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c) {
        var index = (y + r) * stride + x + c;
        samples[r * 8 + c] = pixels[index] - (predicted == null ? 128 : predicted[index]);
      }
      Vp3ForwardDct.Transform(samples, coefficients);
      for (var i = 0; i < 64; ++i) {
        var position = Vp5ScanOrder.Positions[i];
        var dequant = i == 0 ? this._dequantDc : this._dequantAc;
        levels[i] = (int)Math.Round(coefficients[(position % 8) * 8 + position / 8] / dequant);
      }
      levels[0] = this._PredictDc(block, reference, levels[0]);
      this._WriteCoefficients(writer, block, levels);
    }
  }

  private int _PredictDc(int block, Vp5Reference reference, int absolute) {
    var aboveIndex = this._aboveIndex[block];
    ref var left = ref this._left[Vp5Tables.BlockToContext[block]];
    var count = 0;
    var dc = 0;
    if (left.Reference == reference) {
      dc += left.Dc;
      ++count;
    }
    if (this._above[aboveIndex].Reference == reference) {
      dc += this._above[aboveIndex].Dc;
      ++count;
    }
    for (var side = -1; side <= 1 && count < 2; side += 2) {
      if (this._above[aboveIndex + side].Reference != reference)
        continue;
      dc += this._above[aboveIndex + side].Dc;
      ++count;
    }
    var plane = Vp5Tables.BlockToPlane[block];
    if (count == 0)
      dc = this._previousDc[plane, (int)reference];
    else if (count == 2)
      dc /= 2;
    this._previousDc[plane, (int)reference] = (short)absolute;
    this._above[aboveIndex].Dc = (short)absolute;
    this._above[aboveIndex].Reference = reference;
    left.Dc = (short)absolute;
    left.Reference = reference;
    return absolute - dc;
  }

  private void _WriteCoefficients(Vp9BoolEncoder writer, int block, ReadOnlySpan<int> levels) {
    var plane = block > 3 ? 1 : 0;
    var predictor = Vp5Tables.BlockToContext[block];
    var above = this._aboveIndex[block];
    var context = 6 * this._coefficientContexts[predictor, 0] + this._above[above].NotNullDc;
    Span<byte> model = stackalloc byte[11];
    Span<byte> conditional = stackalloc byte[5];
    for (var node = 0; node < 11; ++node)
      model[node] = this._model.DcValue[plane, node];
    for (var node = 0; node < 5; ++node)
      conditional[node] = this._model.DcCodingType[plane, context, node];
    var last = 63;
    while (last >= 0 && levels[last] == 0)
      --last;
    var scan = 0;
    var codeType = 1;
    for (; scan < 64; ) {
      var value = levels[scan];
      var magnitude = Math.Abs(value);
      writer.WriteBool(conditional[0], magnitude == 0 ? 0 : 1);
      if (magnitude == 0) {
        if (codeType != 0) {
          writer.WriteBool(conditional[1], scan > last ? 0 : 1);
          if (scan > last)
            break;
        }
        codeType = 0;
        this._coefficientContexts[predictor, scan] = 0;
      } else {
        writer.WriteBool(conditional[2], magnitude == 1 ? 0 : 1);
        if (magnitude == 1) {
          codeType = 1;
          this._coefficientContexts[predictor, scan] = 1;
          writer.WriteFlag(value < 0 ? 1 : 0);
        } else {
          codeType = 2;
          writer.WriteBool(conditional[3], magnitude > 4 ? 1 : 0);
          if (magnitude > 4) {
            this._coefficientContexts[predictor, scan] = 4;
            var token = 5;
            while (token > 0 && magnitude < Vp5Tables.CoefficientBias[token + 5])
              --token;
            _WriteTree(writer, Vp5Tables.CoefficientTree, model, token);
            writer.WriteFlag(value < 0 ? 1 : 0);
            var extra = magnitude - Vp5Tables.CoefficientBias[token + 5];
            for (int bit = Vp5Tables.CoefficientBitLength[token]; bit >= 0; --bit)
              writer.WriteBool(Vp5Tables.CoefficientParseTable[token, bit], (extra >> bit) & 1);
          } else {
            writer.WriteBool(conditional[4], magnitude > 2 ? 1 : 0);
            if (magnitude > 2)
              writer.WriteBool(model[5], magnitude - 3);
            this._coefficientContexts[predictor, scan] = (byte)(magnitude == 2 ? 2 : 3);
            writer.WriteFlag(value < 0 ? 1 : 0);
          }
        }
      }
      if (++scan >= 64)
        break;
      var group = Vp5Tables.CoefficientGroups[scan];
      context = this._coefficientContexts[predictor, scan];
      for (var node = 0; node < 11; ++node)
        model[node] = this._model.RunAcValue[plane, codeType, group, node];
      for (var node = 0; node < 5; ++node)
        conditional[node] = group > 2 ? model[node] : this._model.AcCodingType[plane, codeType, group, context, node];
    }
    var previousLast = Math.Min(this._lastCoefficient[predictor], (byte)24);
    this._lastCoefficient[predictor] = (byte)scan;
    if (scan < previousLast)
      for (var i = scan; i <= previousLast; ++i)
        this._coefficientContexts[predictor, i] = 5;
    this._above[above].NotNullDc = this._coefficientContexts[predictor, 0];
  }

  private static int _IntraCost(Vp5Frame source, int row, int column) {
    var cost = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var scale = plane == 0 ? 16 : 8;
      var stride = source.PlaneWidth(plane);
      var samples = source.Plane(plane);
      for (var y = 0; y < scale; ++y)
      for (var x = 0; x < scale; ++x)
        cost += Math.Abs(samples[(row * scale + y) * stride + column * scale + x] - 128);
    }
    return cost;
  }

  private static int _Cost(Vp5Frame source, Vp5Frame reference, int row, int column) {
    var cost = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var scale = plane == 0 ? 16 : 8;
      var stride = source.PlaneWidth(plane);
      var a = source.Plane(plane);
      var b = reference.Plane(plane);
      for (var y = 0; y < scale; ++y)
      for (var x = 0; x < scale; ++x) {
        var index = (row * scale + y) * stride + column * scale + x;
        cost += Math.Abs(a[index] - b[index]);
      }
    }
    return cost;
  }

  private static void _WriteTree(Vp9BoolEncoder writer, ReadOnlySpan<Vp5TreeNode> tree, ReadOnlySpan<byte> probabilities, int value) {
    Span<(int Probability, int Bit)> path = stackalloc (int, int)[16];
    var depth = _FindLeaf(tree, 0, value, path, 0);
    if (depth < 0)
      throw new ArgumentOutOfRangeException(nameof(value));
    for (var i = 0; i < depth; ++i)
      writer.WriteBool(probabilities[path[i].Probability], path[i].Bit);
  }

  private static int _FindLeaf(ReadOnlySpan<Vp5TreeNode> tree, int node, int value, Span<(int, int)> path, int depth) {
    if (tree[node].Value <= 0)
      return -tree[node].Value == value ? depth : -1;
    path[depth] = (tree[node].ProbabilityIndex, 0);
    var found = _FindLeaf(tree, node + 1, value, path, depth + 1);
    if (found >= 0)
      return found;
    path[depth] = (tree[node].ProbabilityIndex, 1);
    return _FindLeaf(tree, node + tree[node].Value, value, path, depth + 1);
  }

  private void _InitializeDefaultModels() {
    for (var component = 0; component < 2; ++component) {
      this._model.VectorSign[component] = 0x80;
      this._model.VectorDeltaCoded[component] = 0x80;
      this._model.VectorLowBits[component, 0] = 0x55;
      this._model.VectorLowBits[component, 1] = 0x80;
      for (var node = 0; node < 7; ++node)
        this._model.VectorHighBits[component, node] = 0x80;
    }

    for (var context = 0; context < 3; ++context)
    for (var type = 0; type < 10; ++type)
    for (var statistic = 0; statistic < 2; ++statistic)
      this._model.TypeStats[context, type, statistic] = Vp5Tables.DefaultMacroblockTypeStats[context, type, statistic];
  }

  private void _ComputeTypeProbabilities() {
    Span<int> weights = stackalloc int[10];
    for (var context = 0; context < 3; ++context) {
      for (var type = 0; type < 10; ++type)
        weights[type] = 100 * this._model.TypeStats[context, type, 1];

      for (var previous = 0; previous < 10; ++previous) {
        var saved = weights[previous];
        weights[previous] = 0;

        var p02 = weights[0] + weights[2];
        var p34 = weights[3] + weights[4];
        var p0234 = p02 + p34;
        var p17 = weights[1] + weights[7];
        var p56 = weights[5] + weights[6];
        var p89 = weights[8] + weights[9];
        var p5689 = p56 + p89;
        var p156789 = p17 + p5689;
        var same = this._model.TypeStats[context, previous, 0];
        var other = this._model.TypeStats[context, previous, 1];

        this._model.TypeProbabilities[context, previous, 0] = (byte)(255 - 255 * same / (1 + same + other));
        this._model.TypeProbabilities[context, previous, 1] = (byte)(1 + 255 * p0234 / (1 + p0234 + p156789));
        this._model.TypeProbabilities[context, previous, 2] = (byte)(1 + 255 * p02 / (1 + p0234));
        this._model.TypeProbabilities[context, previous, 3] = (byte)(1 + 255 * p17 / (1 + p156789));
        this._model.TypeProbabilities[context, previous, 4] = (byte)(1 + 255 * weights[0] / (1 + p02));
        this._model.TypeProbabilities[context, previous, 5] = (byte)(1 + 255 * weights[3] / (1 + p34));
        this._model.TypeProbabilities[context, previous, 6] = (byte)(1 + 255 * weights[1] / (1 + p17));
        this._model.TypeProbabilities[context, previous, 7] = (byte)(1 + 255 * p56 / (1 + p5689));
        this._model.TypeProbabilities[context, previous, 8] = (byte)(1 + 255 * weights[5] / (1 + p56));
        this._model.TypeProbabilities[context, previous, 9] = (byte)(1 + 255 * weights[8] / (1 + p89));

        weights[previous] = saved;
      }
    }
  }

  private void _ComputeCoefficientContexts() {
    for (var planeType = 0; planeType < 2; ++planeType)
    for (var context = 0; context < 36; ++context)
    for (var node = 0; node < 5; ++node) {
      var scaled = (this._model.DcValue[planeType, node] * Vp5Tables.DcContextLinear[node, context, 0] + 128) >> 8;
      this._model.DcCodingType[planeType, context, node] =
        (byte)Math.Clamp(scaled + Vp5Tables.DcContextLinear[node, context, 1], 1, 254);
    }

    for (var codeType = 0; codeType < 3; ++codeType)
    for (var planeType = 0; planeType < 2; ++planeType)
    for (var group = 0; group < 3; ++group)
    for (var context = 0; context < 6; ++context)
    for (var node = 0; node < 5; ++node) {
      var scaled = (this._model.RunAcValue[planeType, codeType, group, node]
        * Vp5Tables.AcContextLinear[codeType, group, node, context, 0] + 128) >> 8;
      this._model.AcCodingType[planeType, codeType, group, context, node] =
        (byte)Math.Clamp(scaled + Vp5Tables.AcContextLinear[codeType, group, node, context, 1], 1, 254);
    }
  }

  private void _ResetDirectCurrentPrediction() {
    Array.Clear(this._previousDc);

    // Chrominance starts from mid-grey and luminance from black, which is the format's own asymmetry
    // and not a choice: the two chrominance planes are signed around 128 and the luminance one is not.
    this._previousDc[1, (int)Vp5Reference.Current] = 128;
    this._previousDc[2, (int)Vp5Reference.Current] = 128;

    for (var i = 0; i < this._above.Length; ++i)
      this._above[i] = new() { Reference = Vp5Reference.None };

    // The two entries the chrominance block indices start one past are marked as belonging to the
    // current picture so that the first chrominance block of a row finds no usable neighbour above
    // rather than the last luminance block of the row before.
    this._above[2 * this._width + 2].Reference = Vp5Reference.Current;
    this._above[3 * this._width + 4].Reference = Vp5Reference.Current;
  }

  private void _ResetAboveIndices() {
    this._aboveIndex[0] = 1;
    this._aboveIndex[1] = 2;
    this._aboveIndex[2] = 1;
    this._aboveIndex[3] = 2;
    this._aboveIndex[4] = 2 * this._width + 3;
    this._aboveIndex[5] = 3 * this._width + 5;
  }

  private void _AdvanceAboveIndices() {
    this._aboveIndex[0] += 2;
    this._aboveIndex[1] += 2;
    this._aboveIndex[2] += 2;
    this._aboveIndex[3] += 2;
    this._aboveIndex[4] += 1;
    this._aboveIndex[5] += 1;
  }
}
