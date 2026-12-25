using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>Encodes one RealVideo 6 picture, intra or predicted, out of 16x16 coding units.</summary>
/// <remarks>
/// The subset written is deliberately small: every 64x64 unit is split down to 16x16 units, each of
/// them coded as intra (planar, DC, horizontal or vertical), as a skip, or as a single whole-unit
/// vector at whole-sample precision with a 16x16 residual transform. No B pictures, no second forward
/// reference, no 4x4 or 8x8 units, no per-unit quantiser changes. Each unit is reconstructed with the
/// same <see cref="Rv60Picture"/> the decoder runs, prediction, residual and deblocking alike, so the
/// next unit and the next picture are predicted from exactly what a decoder will hold.
/// </remarks>
internal sealed class Rv60PictureEncoder {

  private const int _SEARCH_RANGE = 8;
  private static readonly int[] _IntraModes = [1, 0, 26, 10];

  private readonly Rv60Frame _source;
  private readonly Rv60Picture _picture;
  private readonly int _quantiser;
  private readonly bool _isIntra;

  private readonly short[] _luma = new short[256];
  private readonly short[] _cb = new short[64];
  private readonly short[] _cr = new short[64];
  private readonly int[] _lumaLevels = new int[256];
  private readonly int[] _cbLevels = new int[64];
  private readonly int[] _crLevels = new int[64];

  internal Rv60PictureEncoder(Rv60Frame source, Rv60FrameHeader header, Rv60Frame target, Rv60Frame? previous) {
    this._source = source;
    this._quantiser = header.Quantiser;
    this._isIntra = header.Type == Rv60PictureType.Intra;
    this._picture = new(header, target, previous, null);
  }

  /// <summary>Codes every row of 64x64 units and returns each row's bytes.</summary>
  internal List<byte[]> EncodeRows() {
    var rows = new List<byte[]>(this._picture.UnitsDown);
    var unit = new Rv60CodingUnit();
    for (var row = 0; row < this._picture.UnitsDown; ++row) {
      var writer = new Rv60BitWriter();
      for (var column = 0; column < this._picture.UnitsAcross; ++column) {
        this._picture.CodedBlocks.AsSpan().Clear();
        this._picture.SplitPosition = 0;
        this._EncodeTree(writer, unit, column << 6, row << 6, 64);

        if (this._picture.Header.Deblock) {
          this._picture.SplitPosition = 0;
          this._picture.DeblockUnit(column << 6, row << 6, 6, this._quantiser);
        }
      }

      rows.Add(writer.ToArray());
    }

    return rows;
  }

  private void _EncodeTree(Rv60BitWriter writer, Rv60CodingUnit unit, int x, int y, int size) {
    var picture = this._picture;
    if (x >= picture.AlignedWidth || y >= picture.AlignedHeight)
      return;

    var forced = x + size > picture.AlignedWidth || y + size > picture.AlignedHeight;
    var split = size > 16;
    picture.Splits[picture.SplitPosition++] = split;
    if (!forced)
      writer.WriteBit(split ? 1 : 0);

    if (split) {
      var half = size >> 1;
      this._EncodeTree(writer, unit, x, y, half);
      this._EncodeTree(writer, unit, x + half, y, half);
      this._EncodeTree(writer, unit, x, y + half, half);
      this._EncodeTree(writer, unit, x + half, y + half, half);
      return;
    }

    unit.Place(picture, x, y);
    if (this._isIntra)
      this._EncodeIntra(writer, unit);
    else
      this._EncodePredicted(writer, unit);
  }

  // ------------------------------------------------------------------------------------------
  // Mode decisions
  // ------------------------------------------------------------------------------------------

  private int _Sad(int x, int y) {
    var target = this._picture.Target;
    var source = this._source;
    var sum = 0;
    for (var j = 0; j < 16; ++j)
      for (var i = 0; i < 16; ++i)
        sum += Math.Abs(target.Luma[(y + j) * target.LumaStride + x + i] - source.Luma[(y + j) * source.LumaStride + x + i]);

    for (var plane = 1; plane < 3; ++plane) {
      var t = target.Plane(plane);
      var s = source.Plane(plane);
      for (var j = 0; j < 8; ++j)
        for (var i = 0; i < 8; ++i)
          sum += Math.Abs(t[((y >> 1) + j) * target.ChromaStride + (x >> 1) + i] - s[((y >> 1) + j) * source.ChromaStride + (x >> 1) + i]);
    }

    return sum;
  }

  /// <summary>Tries the intra modes and leaves the unit predicted with the best; returns its cost.</summary>
  private int _ChooseIntra(Rv60CodingUnit unit, out int bestMode) {
    var picture = this._picture;
    picture.ClearUnit(unit, 16);
    unit.Type = Rv60CodingUnitType.Intra;
    unit.Partition = Rv60PartitionType.Full;
    bestMode = 1;
    var best = int.MaxValue;
    foreach (var mode in _IntraModes) {
      this._SignalIntra(unit, mode);
      picture.Reconstruct(unit, 16);
      picture.PredictIntra(unit, 16);
      var cost = this._Sad(unit.X, unit.Y);
      if (cost < best) {
        best = cost;
        bestMode = mode;
      }
    }

    this._SignalIntra(unit, bestMode);
    picture.Reconstruct(unit, 16);
    picture.PredictIntra(unit, 16);
    return best;
  }

  private void _SignalIntra(Rv60CodingUnit unit, int mode) {
    Span<int> candidates = stackalloc int[3];
    this._picture.CandidateModes(unit, 16, 0, candidates);
    var index = candidates.IndexOf(mode);
    if (index >= 0) {
      unit.IntraSignal[0] = Rv60IntraSignal.Index;
      unit.IntraParameter[0] = index;
      return;
    }

    var below = 0;
    foreach (var candidate in candidates)
      if (candidate < mode)
        ++below;

    unit.IntraSignal[0] = Rv60IntraSignal.Mode;
    unit.IntraParameter[0] = mode - below;
  }

  private void _EncodeIntra(Rv60BitWriter writer, Rv60CodingUnit unit) {
    this._ChooseIntra(unit, out _);
    if (!this._isIntra)
      writer.WriteBits((int)Rv60CodingUnitType.Intra, 2);

    if (unit.IntraSignal[0] == Rv60IntraSignal.Index) {
      writer.WriteBit(1);
      writer.WriteCode012(unit.IntraParameter[0]);
    } else {
      writer.WriteBit(0);
      writer.WriteBits(unit.IntraParameter[0], 5);
    }

    this._CodeResidual(writer, unit, true);
  }

  private void _EncodePredicted(Rv60BitWriter writer, Rv60CodingUnit unit) {
    var picture = this._picture;
    var x = unit.X;
    var y = unit.Y;

    // Skip: the first merge candidate, with no residual.
    unit.Type = Rv60CodingUnitType.Skip;
    unit.Partition = Rv60PartitionType.Full;
    unit.Motion[0] = new(Rv60Reference.Skip0, 0, 0, 0, 0);
    picture.Reconstruct(unit, 16);
    picture.PredictInter(unit, 16);
    var skipCost = this._Sad(x, y);
    var step = Rv60Tables.QuantiserStep[this._quantiser];
    if (skipCost * 16 <= step * 64) {
      writer.WriteBits((int)Rv60CodingUnitType.Skip, 2);
      writer.WriteBit(0);
      return;
    }

    // A whole-sample vector, searched over the previous picture's luma.
    var (vectorX, vectorY, interCost) = this._Search(x, y);
    var intraCost = this._ChooseIntra(unit, out _);
    if (intraCost < interCost && intraCost < skipCost) {
      this._EncodeIntra(writer, unit);
      return;
    }

    if (skipCost <= interCost) {
      unit.Type = Rv60CodingUnitType.Inter;
      unit.Partition = Rv60PartitionType.Full;
      unit.Motion[0] = new(Rv60Reference.Skip0, 0, 0, 0, 0);
      picture.ClearUnit(unit, 16);
      picture.Reconstruct(unit, 16);
      picture.PredictInter(unit, 16);
      writer.WriteBits((int)Rv60CodingUnitType.Inter, 2);
      writer.WriteBit(0);
      this._CodeResidual(writer, unit, false);
      return;
    }

    unit.Type = Rv60CodingUnitType.InterWithVector;
    unit.Partition = Rv60PartitionType.Full;
    var probe = new Rv60Motion(Rv60Reference.Previous, 0, 0, 0, 0);
    var (px, py, _, _) = picture.PredictVector(x >> 2, y >> 2, 4, probe);
    var differenceX = vectorX * 4 - px;
    var differenceY = vectorY * 4 - py;
    unit.Motion[0] = new(Rv60Reference.Previous, (short)differenceX, (short)differenceY, 0, 0);
    picture.ClearUnit(unit, 16);
    picture.Reconstruct(unit, 16);
    picture.PredictInter(unit, 16);

    writer.WriteBits((int)Rv60CodingUnitType.InterWithVector, 2);
    writer.WriteBits((int)Rv60PartitionType.Full, 3);
    writer.WriteInterleavedSignedGolomb(differenceX);
    writer.WriteInterleavedSignedGolomb(differenceY);
    this._CodeResidual(writer, unit, false);
  }

  private (int X, int Y, int Cost) _Search(int x, int y) {
    var reference = this._previousLuma;
    var source = this._source;
    var stride = source.LumaStride;
    var width = source.AlignedWidth;
    var height = source.AlignedHeight;
    var bestX = 0;
    var bestY = 0;
    var best = int.MaxValue;
    for (var dy = -_SEARCH_RANGE; dy <= _SEARCH_RANGE; ++dy)
      for (var dx = -_SEARCH_RANGE; dx <= _SEARCH_RANGE; ++dx) {
        var sum = Math.Abs(dx) + Math.Abs(dy);
        for (var j = 0; j < 16 && sum < best; ++j) {
          var ry = Math.Clamp(y + j + dy, 0, height - 1) * stride;
          var sy = (y + j) * stride;
          for (var i = 0; i < 16; ++i)
            sum += Math.Abs(reference![ry + Math.Clamp(x + i + dx, 0, width - 1)] - source.Luma[sy + x + i]);
        }

        if (sum < best) {
          best = sum;
          bestX = dx;
          bestY = dy;
        }
      }

    // The chroma error of the chosen vector is not searched, but is counted in the comparison.
    return (bestX, bestY, best + best / 4);
  }

  private byte[]? _previousLuma;

  internal Rv60PictureEncoder WithReferenceLuma(byte[]? luma) {
    this._previousLuma = luma;
    return this;
  }

  // ------------------------------------------------------------------------------------------
  // Residual
  // ------------------------------------------------------------------------------------------

  private void _CodeResidual(Rv60BitWriter writer, Rv60CodingUnit unit, bool isIntra) {
    var picture = this._picture;
    var target = picture.Target;
    var source = this._source;
    var x = unit.X;
    var y = unit.Y;
    var steps = Rv60Tables.QuantiserStep;
    var lumaStep = steps[this._quantiser];
    var chromaDc = steps[Rv60Tables.ChromaDcQuantiser[this._quantiser]];
    var chromaAc = steps[Rv60Tables.ChromaAcQuantiser[this._quantiser]];
    var deadZone = isIntra ? 1d / 3 : 1d / 6;

    Span<int> residual = stackalloc int[256];
    Span<double> coefficients = stackalloc double[256];

    for (var j = 0; j < 16; ++j)
      for (var i = 0; i < 16; ++i)
        residual[j * 16 + i] = source.Luma[(y + j) * source.LumaStride + x + i] - target.Luma[(y + j) * target.LumaStride + x + i];
    Rv60ForwardTransform.For(16).Apply(residual, coefficients);
    for (var k = 0; k < 256; ++k)
      this._lumaLevels[k] = _Quantise(coefficients[k], lumaStep, deadZone);

    var chromaResidual = residual[..64];
    var chromaCoefficients = coefficients[..64];
    for (var plane = 1; plane < 3; ++plane) {
      var levels = plane == 1 ? this._cbLevels : this._crLevels;
      var t = target.Plane(plane);
      var s = source.Plane(plane);
      for (var j = 0; j < 8; ++j)
        for (var i = 0; i < 8; ++i)
          chromaResidual[j * 8 + i] = s[((y >> 1) + j) * source.ChromaStride + (x >> 1) + i] - t[((y >> 1) + j) * target.ChromaStride + (x >> 1) + i];
      Rv60ForwardTransform.For(8).Apply(chromaResidual, chromaCoefficients);
      for (var k = 0; k < 64; ++k)
        levels[k] = _Quantise(chromaCoefficients[k], k == 0 ? chromaDc : chromaAc, deadZone);
    }

    var pattern = 0;
    for (var i = 0; i < 16; ++i)
      if (_GroupHasLevels(this._lumaLevels, (i & 3) * 4 + (i >> 2) * 64, 16))
        pattern |= 1 << i;
    for (var i = 0; i < 4; ++i) {
      var at = (i & 1) * 4 + (i & 2) * 16;
      if (_GroupHasLevels(this._cbLevels, at, 8))
        pattern |= 1 << (16 + i);
      if (_GroupHasLevels(this._crLevels, at, 8))
        pattern |= 1 << (20 + i);
    }

    writer.WriteBit(pattern != 0 ? 1 : 0);
    if (pattern == 0)
      return;

    var unitPosition = ((x & 63) >> 3) + ((y & 63) >> 3) * 8;
    picture.MarkCluster(unitPosition, 0, 0);

    var set = Rv60Tables.QuantiserToSet[this._quantiser];
    var subset = isIntra ? 1 : 3;
    var (s0, s1, s2, s3) = Rv60Coefficients.SplitPattern16(pattern);
    var books = Rv60CodeBooks.CodedBlockPattern;
    books[set, subset, 0].Write(writer, s0);
    books[set, subset, 1].Write(writer, s1);
    books[set, subset, 2].Write(writer, s2);
    books[set, subset, 3].Write(writer, s3);

    var codes = Rv60Coefficients.CodesFor(isIntra, this._quantiser);
    Array.Clear(this._luma);
    Array.Clear(this._cb);
    Array.Clear(this._cr);
    for (var i = 0; i < 16; ++i)
      if (((pattern >> i) & 1) != 0)
        _WriteGroup(writer, codes, true, this._lumaLevels, this._luma, (i & 3) * 4 + (i >> 2) * 64, 16, lumaStep, lumaStep);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (16 + i)) & 1) != 0)
        _WriteGroup(writer, codes, false, this._cbLevels, this._cb, (i & 1) * 4 + (i & 2) * 16, 8, i == 0 ? chromaDc : chromaAc, chromaAc);
    for (var i = 0; i < 4; ++i)
      if (((pattern >> (20 + i)) & 1) != 0)
        _WriteGroup(writer, codes, false, this._crLevels, this._cr, (i & 1) * 4 + (i & 2) * 16, 8, i == 0 ? chromaDc : chromaAc, chromaAc);

    picture.AddCluster16(x, y, pattern, this._luma, this._cb, this._cr);
  }

  /// <summary>The largest level whose dequantised value still fits the decoder's sixteen-bit coefficients and escape code.</summary>
  private static int _Quantise(double coefficient, int step, double deadZone) {
    var magnitude = (int)(Math.Abs(coefficient) * 16 / step + 1 - deadZone - 0.5);
    if (magnitude <= 0)
      return 0;

    var limit = Math.Min(530, (32767 * 16 - 8) / step);
    magnitude = Math.Min(magnitude, limit);
    return coefficient < 0 ? -magnitude : magnitude;
  }

  private static bool _GroupHasLevels(int[] levels, int at, int stride) {
    for (var j = 0; j < 4; ++j)
      for (var i = 0; i < 4; ++i)
        if (levels[at + j * stride + i] != 0)
          return true;

    return false;
  }

  /// <summary>Writes one 4x4 group and stores what the decoder will dequantise it to.</summary>
  private static void _WriteGroup(
    Rv60BitWriter writer, Rv60CoefficientCodes codes, bool isLuma, int[] levels, short[] dequantised,
    int at, int stride, int dcStep, int acStep) {
    var kind = isLuma ? 0 : 1;
    Span<int> sub = stackalloc int[16];

    // The four 2x2 sub-groups in coding order, each as its four levels in coding order.
    void Gather(Span<int> into, int origin, bool transposed) {
      into[0] = levels[origin];
      into[1] = transposed ? levels[origin + stride] : levels[origin + 1];
      into[2] = transposed ? levels[origin + 1] : levels[origin + stride];
      into[3] = levels[origin + stride + 1];
    }

    Gather(sub[..4], at, false);
    Gather(sub.Slice(4, 4), at + 2, false);
    Gather(sub.Slice(8, 4), at + 2 * stride, true);
    Gather(sub.Slice(12, 4), at + 2 * stride + 2, false);

    var descriptors = new int[4];
    for (var g = 0; g < 4; ++g)
      descriptors[g] = _Descriptor(sub.Slice(g * 4, 4));

    var first = (descriptors[0] << 3) | ((descriptors[1] != 0 ? 1 : 0) << 2) | ((descriptors[2] != 0 ? 1 : 0) << 1) | (descriptors[3] != 0 ? 1 : 0);
    codes.First[kind].Write(writer, first);
    if (descriptors[0] != 0)
      _WriteLevels(writer, codes, sub[..4]);
    if (descriptors[1] != 0) {
      codes.Middle[kind].Write(writer, descriptors[1]);
      _WriteLevels(writer, codes, sub.Slice(4, 4));
    }
    if (descriptors[2] != 0) {
      codes.Middle[kind].Write(writer, descriptors[2]);
      _WriteLevels(writer, codes, sub.Slice(8, 4));
    }
    if (descriptors[3] != 0) {
      codes.Last[kind].Write(writer, descriptors[3]);
      _WriteLevels(writer, codes, sub.Slice(12, 4));
    }

    for (var j = 0; j < 4; ++j)
      for (var i = 0; i < 4; ++i) {
        var position = at + j * stride + i;
        dequantised[position] = Rv60Coefficients.Dequantise(levels[position], position == at ? dcStep : acStep);
      }
  }

  private static int _Descriptor(ReadOnlySpan<int> levels) {
    var l0 = Math.Min(Math.Abs(levels[0]), 3);
    var l1 = Math.Min(Math.Abs(levels[1]), 2);
    var l2 = Math.Min(Math.Abs(levels[2]), 2);
    var l3 = Math.Min(Math.Abs(levels[3]), 2);
    if ((l0 | l1 | l2 | l3) == 0)
      return 0;

    // rv60_dsc_to_lx lists (l0, l1, l2, l3) in base-3 order of the last three, l0 slowest, without (0,0,0,0).
    return l0 * 27 + l1 * 9 + l2 * 3 + l3;
  }

  private static void _WriteLevels(Rv60BitWriter writer, Rv60CoefficientCodes codes, ReadOnlySpan<int> levels) {
    for (var i = 0; i < 4; ++i) {
      var escape = i == 0 ? 3 : 2;
      var magnitude = Math.Abs(levels[i]);
      if (magnitude >= escape) {
        var excess = magnitude - escape;
        if (excess <= 23)
          codes.Escape.Write(writer, excess);
        else {
          var bits = 31 - int.LeadingZeroCount(excess - 22);
          codes.Escape.Write(writer, 23 + bits);
          writer.WriteBits(excess - 22 - (1 << bits), bits);
        }
      }

      if (magnitude != 0)
        writer.WriteBit(levels[i] < 0 ? 1 : 0);
    }
  }
}
