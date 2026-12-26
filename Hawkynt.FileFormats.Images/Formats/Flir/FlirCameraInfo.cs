using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.Flir;

/// <summary>The calibration and object parameters of a CameraInfo record, and the radiometric conversion they define.</summary>
/// <remarks>Field offsets from ExifTool's FLIR CameraInfo table (facts only). Temperatures are kelvin as stored; the
/// relative humidity is a fraction (a stored value above 2 is a percentage and is divided by 100, as ExifTool does).
/// The compensated conversion follows the atmospheric and window model of Minkina and Dudzik, as ported to flirpy's
/// <c>raw2temp</c> (MIT).</remarks>
public sealed record FlirCameraInfo {
  public float Emissivity { get; init; }
  public float ObjectDistance { get; init; }
  public float ReflectedApparentTemperature { get; init; }
  public float AtmosphericTemperature { get; init; }
  public float IrWindowTemperature { get; init; }
  public float IrWindowTransmission { get; init; }
  public float RelativeHumidity { get; init; }
  public float PlanckR1 { get; init; }
  public float PlanckB { get; init; }
  public float PlanckF { get; init; }
  public int PlanckO { get; init; }
  public float PlanckR2 { get; init; }
  public float AtmosphericTransAlpha1 { get; init; }
  public float AtmosphericTransAlpha2 { get; init; }
  public float AtmosphericTransBeta1 { get; init; }
  public float AtmosphericTransBeta2 { get; init; }
  public float AtmosphericTransX { get; init; }
  public string CameraModel { get; init; } = string.Empty;
  public string CameraSerialNumber { get; init; } = string.Empty;
  public string LensModel { get; init; } = string.Empty;
  /// <summary>The record bytes, every field this type does not name included.</summary>
  public byte[] Data { get; init; } = [];

  private const int _MinimumLength = 0x310;

  /// <summary>Whether the Planck constants can turn a count into a temperature at all.</summary>
  public bool HasCalibration
    => float.IsFinite(this.PlanckR1) && float.IsFinite(this.PlanckR2) && float.IsFinite(this.PlanckB) && float.IsFinite(this.PlanckF)
      && this.PlanckR1 != 0 && this.PlanckR2 != 0 && this.PlanckB != 0;

  /// <summary>Reads a CameraInfo record: word 0 is 2 in the record's own byte order.</summary>
  public static FlirCameraInfo FromRecord(byte[] data) {
    if (data.Length < _MinimumLength)
      throw new System.IO.InvalidDataException($"FLIR camera info record is {data.Length} bytes; at least {_MinimumLength} are needed.");
    var little = BinaryPrimitives.ReadUInt16LittleEndian(data) == 2;
    if (!little && BinaryPrimitives.ReadUInt16BigEndian(data) != 2)
      throw new System.IO.InvalidDataException("FLIR camera info record has no byte order mark.");
    float F(int at) => little ? BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(at));
    int I(int at) => little ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));
    string S(int at, int length) {
      var span = data.AsSpan(at, Math.Min(length, data.Length - at));
      var end = span.IndexOf((byte)0);
      return Encoding.Latin1.GetString(end < 0 ? span : span[..end]).Trim();
    }

    var humidity = F(0x3C);
    return new() {
      Emissivity = F(0x20),
      ObjectDistance = F(0x24),
      ReflectedApparentTemperature = F(0x28),
      AtmosphericTemperature = F(0x2C),
      IrWindowTemperature = F(0x30),
      IrWindowTransmission = F(0x34),
      RelativeHumidity = humidity > 2 ? humidity / 100 : humidity,
      PlanckR1 = F(0x58),
      PlanckB = F(0x5C),
      PlanckF = F(0x60),
      AtmosphericTransAlpha1 = F(0x70),
      AtmosphericTransAlpha2 = F(0x74),
      AtmosphericTransBeta1 = F(0x78),
      AtmosphericTransBeta2 = F(0x7C),
      AtmosphericTransX = F(0x80),
      CameraModel = S(0xD4, 32),
      CameraSerialNumber = S(0x104, 16),
      LensModel = data.Length >= 0x190 ? S(0x170, 32) : string.Empty,
      PlanckO = I(0x308),
      PlanckR2 = F(0x30C),
      Data = data,
    };
  }

  /// <summary>The blackbody temperature, in kelvin, a count stands for: B / ln(R1 / (R2 (count + O)) + F).</summary>
  /// <returns>Null where the record holds no calibration or the count lies outside the curve.</returns>
  public double? ToKelvin(double count) {
    if (!this.HasCalibration)
      return null;
    var inner = this.PlanckR1 / (this.PlanckR2 * (count + this.PlanckO)) + this.PlanckF;
    if (!(inner > 1))
      return null;
    var kelvin = this.PlanckB / Math.Log(inner);
    return double.IsFinite(kelvin) && kelvin > 0 ? kelvin : null;
  }

  /// <summary>The object temperature, in kelvin, after removing the reflected, atmospheric and window radiance that the
  /// stored emissivity, distance, humidity and temperatures predict.</summary>
  /// <returns>Null where the record holds no calibration, or its object parameters cannot be used (emissivity or window
  /// transmission not in (0, 1]).</returns>
  public double? ToKelvinCompensated(double count) {
    if (!this.HasCalibration || !(this.Emissivity > 0 && this.Emissivity <= 1) || !(this.IrWindowTransmission > 0 && this.IrWindowTransmission <= 1))
      return null;
    double r1 = this.PlanckR1, r2 = this.PlanckR2, b = this.PlanckB, f = this.PlanckF, o = this.PlanckO;
    double e = this.Emissivity, irt = this.IrWindowTransmission;
    var atmosphereC = this.AtmosphericTemperature - 273.15;
    double Radiance(double kelvin) => r1 / (r2 * (Math.Exp(b / kelvin) - f)) - o;

    var water = this.RelativeHumidity * Math.Exp(1.5587 + 0.06939 * atmosphereC - 0.00027816 * atmosphereC * atmosphereC + 0.00000068455 * atmosphereC * atmosphereC * atmosphereC);
    var half = Math.Sqrt(this.ObjectDistance / 2.0);
    var tau = this.AtmosphericTransX * Math.Exp(-half * (this.AtmosphericTransAlpha1 + this.AtmosphericTransBeta1 * Math.Sqrt(water)))
      + (1 - this.AtmosphericTransX) * Math.Exp(-half * (this.AtmosphericTransAlpha2 + this.AtmosphericTransBeta2 * Math.Sqrt(water)));

    var reflected = Radiance(this.ReflectedApparentTemperature);
    var atmosphere = Radiance(this.AtmosphericTemperature);
    var window = Radiance(this.IrWindowTemperature);
    var reflectedAttenuated = (1 - e) / e * reflected;
    var atmosphere1Attenuated = (1 - tau) / e / tau * atmosphere;
    var inverse = 1.0 / e / tau / irt;
    var windowAttenuated = (1 - irt) * inverse * window;
    var divided = inverse / tau;
    var atmosphere2Attenuated = (1 - tau) * divided * atmosphere;
    var objectRadiance = count * divided - atmosphere1Attenuated - atmosphere2Attenuated - windowAttenuated - reflectedAttenuated;
    var inner = r1 / (r2 * (objectRadiance + o)) + f;
    if (!(inner > 1))
      return null;
    var kelvin = b / Math.Log(inner);
    return double.IsFinite(kelvin) && kelvin > 0 ? kelvin : null;
  }
}
