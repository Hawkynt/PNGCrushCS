using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// Codes one plane of residuals with the binary context coder: a zero flag, a sign, two "larger
/// than" flags, a unary exponent and an inverted mantissa, each under contexts built from the
/// neighbouring residuals. See <c>Codecs/Msud.md</c>, "Residual binarisation" and "Contexts".
/// </summary>
internal static class MsudResidualCoder {

  private const int _MAX_EXPONENT = 6;

  /// <summary>Decodes <paramref name="residuals"/>.Length residuals from the run at <paramref name="start"/>.</summary>
  /// <returns>The bytes the run took.</returns>
  internal static int Decode(ReadOnlySpan<byte> packet, int start, MsudContextModel model, Span<byte> residuals, int width) {
    var decoder = new MsudRangeDecoder(packet, start, skipFirst: false);
    var window = new Neighbours();
    for (var i = 0; i < residuals.Length; ++i) {
      var magnitude = 0;
      var negative = false;
      if (decoder.DecodeBit(model.Zero, window.ZeroContext(model))) {
        negative = !decoder.DecodeBit(model.Sign, window.SignContext(model));
        var set = negative ? 1 : 0;
        magnitude = 1;
        if (decoder.DecodeBit(model.AboveOne, window.AboveOneContext(model, set))) {
          magnitude = 2;
          if (decoder.DecodeBit(model.AboveTwo, window.AboveTwoContext(model, set))) {
            var exponentBase = window.ExponentBase(model, set);
            var exponent = 0;
            while (exponent < _MAX_EXPONENT && !decoder.DecodeBit(model.Exponent, exponentBase + exponent))
              ++exponent;

            var value = 1;
            var mantissaBase = window.MantissaBase(model, set, exponent);
            for (var j = 0; j < exponent; ++j)
              value = value << 1 | (decoder.DecodeBit(model.Mantissa, mantissaBase + j) ? 0 : 1);
            magnitude = value + 2;
          }
        }
      }

      var residual = negative ? -magnitude : magnitude;
      residuals[i] = unchecked((byte)residual);
      window.Advance(residuals, i, width, residual);
    }
    return decoder.Consumed;
  }

  /// <summary>Appends the coded run of <paramref name="residuals"/> to <paramref name="output"/>.</summary>
  internal static void Encode(List<byte> output, MsudContextModel model, ReadOnlySpan<byte> residuals, int width) {
    var encoder = new MsudRangeEncoder(output);
    var window = new Neighbours();
    for (var i = 0; i < residuals.Length; ++i) {
      var residual = (int)(sbyte)residuals[i];
      var magnitude = Math.Abs(residual);
      encoder.EncodeBit(model.Zero, window.ZeroContext(model), magnitude != 0);
      if (magnitude != 0) {
        var negative = residual < 0;
        var set = negative ? 1 : 0;
        encoder.EncodeBit(model.Sign, window.SignContext(model), !negative);
        encoder.EncodeBit(model.AboveOne, window.AboveOneContext(model, set), magnitude > 1);
        if (magnitude > 1) {
          encoder.EncodeBit(model.AboveTwo, window.AboveTwoContext(model, set), magnitude > 2);
          if (magnitude > 2) {
            var value = magnitude - 2;
            var exponent = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)value);
            var exponentBase = window.ExponentBase(model, set);
            for (var j = 0; j < exponent; ++j)
              encoder.EncodeBit(model.Exponent, exponentBase + j, false);
            if (exponent < _MAX_EXPONENT)
              encoder.EncodeBit(model.Exponent, exponentBase + exponent, true);

            var mantissaBase = window.MantissaBase(model, set, exponent);
            for (var j = 0; j < exponent; ++j)
              encoder.EncodeBit(model.Mantissa, mantissaBase + j, (value >> (exponent - 1 - j) & 1) == 0);
          }
        }
      }

      window.Advance(residuals, i, width, residual);
    }
    encoder.Finish();
  }

  /// <summary>
  /// The neighbouring residuals the contexts read: the last two of the scan, and a window over the
  /// row above and the one above that which slides as the vendor's does, lagging at row starts.
  /// </summary>
  private struct Neighbours {

    private int _left;
    private int _leftLeft;
    private int _above;
    private int _aboveLeft;
    private int _aboveRight;
    private int _twoAbove;
    private int _twoAboveRight;

    internal readonly int ZeroContext(MsudContextModel m)
      => (((m.Quantise(0, 0, this._left) * 8 + m.Quantise(0, 1, this._above)) * 4 + m.Quantise(0, 2, this._aboveLeft)) * 4
          + m.Quantise(0, 2, this._aboveRight)) * 4 + m.Quantise(0, 2, this._twoAbove);

    internal readonly int SignContext(MsudContextModel m)
      => (((m.Quantise(0, 3, this._left) * 16 + m.Quantise(0, 4, this._above)) * 8 + m.Quantise(0, 5, this._aboveLeft)) * 8
          + m.Quantise(0, 5, this._aboveRight)) * 8 + m.Quantise(0, 5, this._twoAbove);

    internal readonly int AboveOneContext(MsudContextModel m, int set)
      => ((((m.Quantise(set, 6, this._left) * 8 + m.Quantise(set, 7, this._above)) * 4 + m.Quantise(set, 8, this._aboveLeft)) * 4
           + m.Quantise(set, 8, this._aboveRight)) * 4 + m.Quantise(set, 8, this._leftLeft)) * 2 + set;

    internal readonly int AboveTwoContext(MsudContextModel m, int set)
      => (((m.Quantise(set, 9, this._left) + m.Quantise(set, 10, this._above) * 8) * 4 + m.Quantise(set, 11, this._aboveLeft)) * 4
          + m.Quantise(set, 11, this._aboveRight)) * 2 + set;

    internal readonly int ExponentBase(MsudContextModel m, int set)
      => ((m.Quantise(set, 12, this._left) + m.Quantise(set, 13, this._above) * 8) * 2 + set) * 6;

    internal readonly int MantissaBase(MsudContextModel m, int set, int exponent)
      => set * 8 + (m.Quantise(set, 14, this._left) + m.Quantise(set, 15, this._above) * 8) * 0x60 - 0x10 + exponent * 0x10;

    internal void Advance(ReadOnlySpan<byte> residuals, int index, int width, int residual) {
      if (index >= width) {
        this._aboveLeft = this._above;
        this._above = this._aboveRight;
        this._aboveRight = _At(residuals, index + 2 - width, index);
        if (index >= 2 * width) {
          this._twoAbove = this._twoAboveRight;
          this._twoAboveRight = _At(residuals, index + 2 - 2 * width, index);
        }
      }
      this._leftLeft = this._left;
      this._left = residual;
    }

    // A plane one sample wide would read the sample after this one, which is not decoded yet; the
    // vendor's buffer holds nought there.
    private static int _At(ReadOnlySpan<byte> residuals, int at, int index) => at <= index ? (sbyte)residuals[at] : 0;
  }
}
