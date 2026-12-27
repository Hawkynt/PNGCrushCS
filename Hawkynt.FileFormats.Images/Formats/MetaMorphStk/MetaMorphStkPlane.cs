using System;

namespace FileFormat.MetaMorphStk;

/// <summary>What the UIC2 and UIC3 tags say about one plane.</summary>
/// <param name="ZDistanceNumerator">Numerator of the distance to the next plane.</param>
/// <param name="ZDistanceDenominator">Denominator of the distance to the next plane.</param>
/// <param name="DateCreated">The Julian day the plane was taken.</param>
/// <param name="TimeCreated">The milliseconds after midnight the plane was taken.</param>
/// <param name="DateModified">The Julian day the plane was last changed.</param>
/// <param name="TimeModified">The milliseconds after midnight the plane was last changed.</param>
/// <param name="WavelengthNumerator">Numerator of the wavelength, from UIC3; 0 without one.</param>
/// <param name="WavelengthDenominator">Denominator of the wavelength, from UIC3; 0 without one.</param>
public readonly record struct MetaMorphStkPlane(
  uint ZDistanceNumerator, uint ZDistanceDenominator, uint DateCreated, uint TimeCreated, uint DateModified, uint TimeModified,
  uint WavelengthNumerator = 0, uint WavelengthDenominator = 0) {

  /// <summary>The distance to the next plane, <c>NaN</c> where the denominator is 0.</summary>
  public double ZDistance => MetaMorphStkTag._Divide(this.ZDistanceNumerator, this.ZDistanceDenominator);

  /// <summary>The wavelength, <c>NaN</c> where the denominator is 0.</summary>
  public double Wavelength => MetaMorphStkTag._Divide(this.WavelengthNumerator, this.WavelengthDenominator);

  /// <summary>When the plane was taken, <c>null</c> where the day lies before the year 1.</summary>
  public DateTime? Created => MetaMorphStkTag.JulianDateTime(this.DateCreated, this.TimeCreated);

  /// <summary>When the plane was last changed, <c>null</c> where the day lies before the year 1.</summary>
  public DateTime? Modified => MetaMorphStkTag.JulianDateTime(this.DateModified, this.TimeModified);
}
