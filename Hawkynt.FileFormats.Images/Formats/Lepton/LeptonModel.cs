using System;

namespace FileFormat.Lepton;

/// <summary>The adaptive contexts of one colour class (luma, or both chroma planes together).</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>ModelPerColor</c>; the context dimensions are the format's
/// and must not change. Each multi-dimensional table is one flat array.
/// </remarks>
internal sealed class LeptonColorModel {
  private const int _NonZero7x7Bins = 9;
  private const int _NonZero7x7Contexts = 9;
  private const int _NonZeroEdgeBins = 7;
  private const int _NumericLengthMax = 12;
  private const int _CoefficientBits = LeptonTables.MaxExponent - 1;
  private const int _ThresholdPriors = 1 << (1 + LeptonTables.ResidualNoiseFloor);
  private const int _ThresholdLengths = 1 + LeptonTables.ResidualNoiseFloor - 2;
  private const int _ThresholdValues = 1 << LeptonTables.ResidualNoiseFloor;

  private readonly LeptonBranch[] _nonZeros7x7 = LeptonBranch.NewArray(_NonZero7x7Contexts * 64);
  private readonly LeptonBranch[] _interiorExponents = LeptonBranch.NewArray(_NonZero7x7Bins * 49 * _NumericLengthMax * LeptonTables.MaxExponent);
  private readonly LeptonBranch[] _interiorNoise = LeptonBranch.NewArray(_NonZero7x7Bins * 49 * _CoefficientBits);
  private readonly LeptonBranch[] _nonZerosVerticalEdge = LeptonBranch.NewArray(8 * 8 * 8);
  private readonly LeptonBranch[] _nonZerosHorizontalEdge = LeptonBranch.NewArray(8 * 8 * 8);
  private readonly LeptonBranch[] _edgeExponents = LeptonBranch.NewArray(_NonZeroEdgeBins * 14 * LeptonTables.MaxExponent * LeptonTables.MaxExponent);
  private readonly LeptonBranch[] _edgeNoise = LeptonBranch.NewArray(_NonZeroEdgeBins * 14 * 3);
  private readonly LeptonBranch[] _residualThresholds = LeptonBranch.NewArray(_ThresholdPriors * _ThresholdLengths * _ThresholdValues);

  /// <summary>Sign contexts: [0][0] for interior coefficients, [0][1..3] for the DC, the rest for edges.</summary>
  public readonly LeptonBranch[] Signs = LeptonBranch.NewArray(3 * _NumericLengthMax);

  public int ReadNonZeros7x7(LeptonBoolDecoder decoder, int contextBin)
    => decoder.GetGrid(this._nonZeros7x7.AsSpan(contextBin * 64, 64));

  public void WriteNonZeros7x7(LeptonBoolEncoder encoder, int contextBin, int count)
    => encoder.PutGrid(count, this._nonZeros7x7.AsSpan(contextBin * 64, 64));

  public int ReadNonZerosEdge(LeptonBoolDecoder decoder, bool horizontal, int estimatedEnd, int nonZerosBin)
    => decoder.GetGrid(this._EdgeCount(horizontal, estimatedEnd, nonZerosBin));

  public void WriteNonZerosEdge(LeptonBoolEncoder encoder, bool horizontal, int estimatedEnd, int nonZerosBin, int count)
    => encoder.PutGrid(count, this._EdgeCount(horizontal, estimatedEnd, nonZerosBin));

  public short ReadInterior(LeptonBoolDecoder decoder, int zig49, int nonZerosBin, int priorBitLength) {
    var cell = nonZerosBin * 49 + zig49;
    return LeptonModel.ReadLengthSignValue(decoder,
      this._interiorExponents.AsSpan((cell * _NumericLengthMax + priorBitLength) * LeptonTables.MaxExponent, LeptonTables.MaxExponent),
      ref this.Signs[0],
      this._interiorNoise.AsSpan(cell * _CoefficientBits, _CoefficientBits));
  }

  public void WriteInterior(LeptonBoolEncoder encoder, short value, int zig49, int nonZerosBin, int priorBitLength) {
    var cell = nonZerosBin * 49 + zig49;
    LeptonModel.WriteLengthSignValue(encoder, value,
      this._interiorExponents.AsSpan((cell * _NumericLengthMax + priorBitLength) * LeptonTables.MaxExponent, LeptonTables.MaxExponent),
      ref this.Signs[0],
      this._interiorNoise.AsSpan(cell * _CoefficientBits, _CoefficientBits));
  }

  /// <summary>Reads one edge coefficient: length, sign, the leading bits by prior, the rest as noise.</summary>
  public short ReadEdge(LeptonBoolDecoder decoder, LeptonQuantization quantization, int zig15, int nonZerosEdge, int prior) {
    var bin = nonZerosEdge - 1;
    var priorAbs = _UnsignedAbs(prior);
    var priorBitLength = Math.Min(LeptonTables.MaxExponent - 1, LeptonTables.BitLength(priorAbs));
    var cell = bin * 14 + zig15;
    var length = decoder.GetUnary(this._edgeExponents.AsSpan((cell * LeptonTables.MaxExponent + priorBitLength) * LeptonTables.MaxExponent, LeptonTables.MaxExponent));
    if (length == 0)
      return 0;

    // The reference keeps the prior in 32 bits but takes the sign context from its low 16.
    var negative = !decoder.Get(ref this.Signs[LeptonTables.SignIndex((short)prior) * _NumericLengthMax + priorBitLength]);
    var value = 1;
    if (length > 1) {
      int minThreshold = quantization.MinNoiseThreshold[zig15];
      var i = length - 2;
      if (i >= minThreshold) {
        var thresholds = this._Thresholds(priorAbs, minThreshold, length);
        var decodedSoFar = 1;
        for (; i >= minThreshold; --i) {
          value = (value << 1) | (decoder.Get(ref thresholds[decodedSoFar]) ? 1 : 0);
          decodedSoFar = Math.Min(value, thresholds.Length - 1);
        }
      }

      if (i >= 0)
        value = (value << (i + 1)) | decoder.GetBits(i + 1, this._edgeNoise.AsSpan(cell * 3, 3));
    }

    return (short)(negative ? -value : value);
  }

  public void WriteEdge(LeptonBoolEncoder encoder, LeptonQuantization quantization, short value, int zig15, int nonZerosEdge, int prior) {
    var bin = nonZerosEdge - 1;
    var priorAbs = _UnsignedAbs(prior);
    var priorBitLength = Math.Min(LeptonTables.MaxExponent - 1, LeptonTables.BitLength(priorAbs));
    var cell = bin * 14 + zig15;
    var magnitude = (uint)Math.Abs((int)value);
    var length = LeptonTables.BitLength(magnitude);
    if (length > LeptonTables.MaxExponent)
      throw new NotSupportedException($"Lepton cannot code a coefficient of magnitude {magnitude}.");

    encoder.PutUnary(length, this._edgeExponents.AsSpan((cell * LeptonTables.MaxExponent + priorBitLength) * LeptonTables.MaxExponent, LeptonTables.MaxExponent));
    if (value == 0)
      return;

    encoder.Put(value >= 0, ref this.Signs[LeptonTables.SignIndex((short)prior) * _NumericLengthMax + priorBitLength]);
    if (length <= 1)
      return;

    int minThreshold = quantization.MinNoiseThreshold[zig15];
    var i = length - 2;
    if (i >= minThreshold) {
      var thresholds = this._Thresholds(priorAbs, minThreshold, length);
      var encodedSoFar = 1;
      for (; i >= minThreshold; --i) {
        var bit = (magnitude & (1u << i)) != 0;
        encoder.Put(bit, ref thresholds[encodedSoFar]);
        encodedSoFar = Math.Min((encodedSoFar << 1) | (bit ? 1 : 0), thresholds.Length - 1);
      }
    }

    if (i >= 0)
      encoder.PutBits((int)magnitude, i + 1, this._edgeNoise.AsSpan(cell * 3, 3));
  }

  private Span<LeptonBranch> _EdgeCount(bool horizontal, int estimatedEnd, int nonZerosBin)
    => (horizontal ? this._nonZerosHorizontalEdge : this._nonZerosVerticalEdge).AsSpan((estimatedEnd * 8 + nonZerosBin) * 8, 8);

  private Span<LeptonBranch> _Thresholds(uint priorAbs, int minThreshold, int length) {
    // The reference indexes with the prior narrowed to 16 bits, as the C++ original did.
    var priorIndex = Math.Min((int)((priorAbs & 0xFFFF) >> minThreshold), _ThresholdPriors - 1);
    var lengthIndex = Math.Min(length - minThreshold - 2, _ThresholdLengths - 1);
    return this._residualThresholds.AsSpan((priorIndex * _ThresholdLengths + lengthIndex) * _ThresholdValues, _ThresholdValues);
  }

  private static uint _UnsignedAbs(int value) => value < 0 ? (uint)-(long)value : (uint)value;
}

/// <summary>The complete adaptive model of one Lepton partition.</summary>
internal sealed class LeptonModel {
  private const int _NumericLengthMax = 12;
  private const int _CoefficientBits = LeptonTables.MaxExponent - 1;

  private readonly LeptonColorModel[] _colors = [new(), new()];
  private readonly LeptonBranch[] _dcExponents = LeptonBranch.NewArray(_NumericLengthMax * 17 * LeptonTables.MaxExponent);
  private readonly LeptonBranch[] _dcNoise = LeptonBranch.NewArray(_NumericLengthMax * _CoefficientBits);

  /// <summary>Luma has its own contexts; every other component shares the second set.</summary>
  public LeptonColorModel ForComponent(int component) => this._colors[component == 0 ? 0 : 1];

  public short ReadDc(LeptonBoolDecoder decoder, int component, short uncertainty, short uncertainty2) {
    var (exponents, noise, sign) = this._DcContexts(uncertainty, uncertainty2);
    return ReadLengthSignValue(decoder, this._dcExponents.AsSpan(exponents, LeptonTables.MaxExponent),
      ref this.ForComponent(component).Signs[sign], this._dcNoise.AsSpan(noise, _CoefficientBits));
  }

  public void WriteDc(LeptonBoolEncoder encoder, int component, short value, short uncertainty, short uncertainty2) {
    var (exponents, noise, sign) = this._DcContexts(uncertainty, uncertainty2);
    WriteLengthSignValue(encoder, value, this._dcExponents.AsSpan(exponents, LeptonTables.MaxExponent),
      ref this.ForComponent(component).Signs[sign], this._dcNoise.AsSpan(noise, _CoefficientBits));
  }

  /// <summary>Offsets of the exponent and noise contexts and the sign index for a DC value.</summary>
  private (int Exponents, int Noise, int Sign) _DcContexts(short uncertainty, short uncertainty2) {
    var spread = Math.Min(LeptonTables.BitLength((ushort)Math.Abs((int)uncertainty)), _NumericLengthMax - 1);
    var offset = LeptonTables.BitLength((ushort)Math.Abs((int)uncertainty2));
    return ((spread * 17 + offset) * LeptonTables.MaxExponent, spread * _CoefficientBits, LeptonTables.SignIndex(uncertainty2) + 1);
  }

  /// <summary>Unary bit length, a sign, then the bits below the leading one.</summary>
  public static short ReadLengthSignValue(LeptonBoolDecoder decoder, Span<LeptonBranch> exponents, ref LeptonBranch sign, Span<LeptonBranch> noise) {
    var length = decoder.GetUnary(exponents);
    if (length == 0)
      return 0;

    var negative = !decoder.Get(ref sign);
    var value = length > 1 ? decoder.GetBits(length - 1, noise) : 0;
    value |= 1 << (length - 1);
    return (short)(negative ? -value : value);
  }

  public static void WriteLengthSignValue(LeptonBoolEncoder encoder, short value, Span<LeptonBranch> exponents, ref LeptonBranch sign, Span<LeptonBranch> noise) {
    var magnitude = (uint)Math.Abs((int)value);
    var length = LeptonTables.BitLength(magnitude);
    if (length > exponents.Length)
      throw new NotSupportedException($"Lepton cannot code a value of magnitude {magnitude}.");

    encoder.PutUnary(length, exponents);
    if (value != 0)
      encoder.Put(value > 0, ref sign);
    if (length > 1)
      encoder.PutBits((int)magnitude, length - 1, noise);
  }
}

