using System.Linq;
using FileFormat.Core;

namespace FileFormat.Imf;

/// <summary>One of the colorimetry systems of ST 2067-21, section 5.3: the labels its descriptors carry.</summary>
/// <param name="Number">The n of COLOR.n.</param>
/// <param name="Transfer">Transfer characteristic: version byte and code.</param>
/// <param name="Equations">Coding equations, for luma and chroma.</param>
/// <param name="Primaries">Colour primaries.</param>
internal sealed record ImfColour(int Number, (byte Version, byte Code) Transfer, (byte Version, byte Code) Equations, (byte Version, byte Code) Primaries) {

  private static readonly ImfColour _Bt601Lines625 = new(1, (0x01, 2), (0x01, 1), (0x06, 2));
  private static readonly ImfColour _Bt601Lines525 = new(2, (0x01, 2), (0x01, 1), (0x06, 1));
  private static readonly ImfColour _Bt709 = new(3, (0x01, 2), (0x01, 2), (0x06, 3));
  private static readonly ImfColour _Bt2020 = new(5, (0x0E, 9), (0x0D, 6), (0x0D, 4));
  private static readonly ImfColour _P3Pq = new(6, (0x0D, 10), (0x0D, 6), (0x0D, 6));
  private static readonly ImfColour _Bt2020Pq = new(7, (0x0D, 10), (0x0D, 6), (0x0D, 4));
  private static readonly ImfColour _Bt2020Hlg = new(8, (0x0D, 11), (0x0D, 6), (0x0D, 4));

  internal byte[] TransferLabel => _Label(this.Transfer.Version, 1, this.Transfer.Code);
  internal byte[] EquationsLabel => _Label(this.Equations.Version, 2, this.Equations.Code);
  internal byte[] PrimariesLabel => _Label(this.Primaries.Version, 3, this.Primaries.Code);

  private static byte[] _Label(byte version, byte item, byte code) => [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, version, 0x04, 0x01, 0x01, 0x01, item, code, 0x00, 0x00];

  /// <summary>The system a picture's colour belongs to, or null where Application 2E has none. What a picture leaves open is taken as BT.709, or BT.601 for small YCbCr.</summary>
  internal static ImfColour? Of(RawImageColorInfo? colour, bool isLumaChroma, int width, int height) {
    var primaries = colour?.Primaries ?? RawColorPrimaries.Unspecified;
    var transfer = colour?.Transfer ?? RawTransferCharacteristic.Unspecified;
    var matrix = !isLumaChroma ? RawMatrixCoefficients.Unspecified : colour?.Matrix ?? RawMatrixCoefficients.Unspecified;
    var isSdr = transfer is RawTransferCharacteristic.Unspecified or RawTransferCharacteristic.Bt709 || !isLumaChroma && transfer == RawTransferCharacteristic.Srgb;
    if (isLumaChroma && matrix == RawMatrixCoefficients.Unspecified)
      matrix = primaries switch {
        RawColorPrimaries.Bt2020 => RawMatrixCoefficients.Bt2020NonConstantLuminance,
        RawColorPrimaries.Bt709 => RawMatrixCoefficients.Bt709,
        RawColorPrimaries.Unspecified => width >= 720 || height >= 576 ? RawMatrixCoefficients.Bt709 : RawMatrixCoefficients.Bt601,
        _ => RawMatrixCoefficients.Bt601,
      };
    if (primaries == RawColorPrimaries.Unspecified && matrix == RawMatrixCoefficients.Bt2020NonConstantLuminance)
      primaries = RawColorPrimaries.Bt2020;

    return (primaries, matrix) switch {
      (RawColorPrimaries.Bt2020, RawMatrixCoefficients.Bt2020NonConstantLuminance or RawMatrixCoefficients.Unspecified) => transfer switch {
        RawTransferCharacteristic.Smpte2084 => _Bt2020Pq,
        RawTransferCharacteristic.HybridLogGamma => _Bt2020Hlg,
        _ => isSdr ? _Bt2020 : null,
      },
      (RawColorPrimaries.DisplayP3, RawMatrixCoefficients.Unspecified) => transfer == RawTransferCharacteristic.Smpte2084 ? _P3Pq : null,
      _ when !isSdr => null,
      (RawColorPrimaries.Unspecified or RawColorPrimaries.Bt709, RawMatrixCoefficients.Bt709 or RawMatrixCoefficients.Unspecified) => _Bt709,
      (RawColorPrimaries.Bt470Bg, RawMatrixCoefficients.Bt601) => _Bt601Lines625,
      (RawColorPrimaries.Smpte170M, RawMatrixCoefficients.Bt601) => _Bt601Lines525,
      (RawColorPrimaries.Unspecified, RawMatrixCoefficients.Bt601) => height is 480 or 486 or 240 ? _Bt601Lines525 : _Bt601Lines625,
      _ => null,
    };
  }

  private static readonly Rational[] _HdRates = [new(25, 1), new(30, 1), new(30000, 1001)];
  private static readonly Rational[] _UhdRates = [.. _HdRates, new(24, 1), new(24000, 1001), new(50, 1), new(60, 1), new(60000, 1001)];
  private static readonly Rational[] _4KRates = [.. _UhdRates, new(120, 1)];

  /// <summary>Whether progressive pictures are one of the combinations of ST 2067-21:2023, Table 3.</summary>
  internal bool IsApplication2E(int width, int height, Rational rate, bool isLumaChroma, bool isHalfChroma, int depth) {
    bool Runs(Rational[] rates) => rates.Any(r => (System.Int128)r.Numerator * rate.Denominator == (System.Int128)rate.Numerator * r.Denominator);
    bool deep = this.Number switch {
      3 => depth is 8 or 10 or 12 or 16,
      6 or 7 => depth is 10 or 12 or 16,
      5 or 8 => depth is 10 or 12,
      _ => false,
    };

    if (!isLumaChroma)
      return width <= 4096 && height <= 3112 && deep && Runs(_4KRates);

    return width <= 1920 && height <= 1080 && this.Number <= 3 && depth is 8 or 10 && Runs(_HdRates)
      || isHalfChroma && width <= 3840 && height <= 2160 && deep && Runs(_UhdRates);
  }
}
