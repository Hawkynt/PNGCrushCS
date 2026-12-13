using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Explicit, calibrated post-processing of ARRIRAW photosite codes.</summary>
/// <remarks>
/// The returned arrays hold interleaved RGB values in raster order, not display RGB. The caller must
/// supply camera calibration and white balance; no claim is made of matching ART's demosaicing.
/// RDD 31:2014 describes the legacy ALEV III path. The LogC4 curve follows ARRI's 2025-01-23
/// specification section 4.1. The ALEV 4 calibration must include scene-relative normalization.
/// </remarks>
public static class ArrirawColorProcessing {
  private const double _LOGC4_A = (262144.0 - 16) / 117.45;
  private const double _LOGC4_B = 928.0 / 1023;
  private const double _LOGC4_C = 95.0 / 1023;
  private static readonly double _logC4T = (Math.Pow(2, 6 - 14 * _LOGC4_C / _LOGC4_B) - 64) / _LOGC4_A;
  private static readonly double _logC4S = 7 * Math.Log(2) * Math.Pow(2, 7 - 14 * _LOGC4_C / _LOGC4_B) / (_LOGC4_A * _LOGC4_B);

  // RDD 31 section 5.6: cut, b, c, d, e, f; a is 5.555556 for every listed exposure index.
  private readonly record struct LogC3Parameters(double Cut, double B, double C, double D, double E, double F) {
    internal double Encode(double value) => value <= this.Cut
      ? this.E * value + this.F
      : this.C * Math.Log10(5.555556 * value + this.B) + this.D;
  }

  private static LogC3Parameters _LogC3(int exposureIndex) => exposureIndex switch {
    160 => new(0.005561, 0.080216, 0.269036, 0.381991, 5.842037, 0.092778),
    200 => new(0.006208, 0.076621, 0.266007, 0.382478, 5.776265, 0.092782),
    250 => new(0.006871, 0.072941, 0.262978, 0.382966, 5.710494, 0.092786),
    320 => new(0.007622, 0.068768, 0.259627, 0.383508, 5.637732, 0.092791),
    400 => new(0.008318, 0.064901, 0.256598, 0.383999, 5.571960, 0.092795),
    500 => new(0.009031, 0.060939, 0.253569, 0.384493, 5.506188, 0.092800),
    640 => new(0.009840, 0.056443, 0.250219, 0.385040, 5.433426, 0.092805),
    800 => new(0.010591, 0.052272, 0.247190, 0.385537, 5.367655, 0.092809),
    1000 => new(0.011361, 0.047996, 0.244161, 0.386036, 5.301883, 0.092814),
    1280 => new(0.012235, 0.043137, 0.240810, 0.386590, 5.229121, 0.092819),
    1600 => new(0.013047, 0.038625, 0.237781, 0.387093, 5.163350, 0.092824),
    _ => throw new NotSupportedException($"RDD 31 does not specify LogC3 coefficients for EI {exposureIndex}."),
  };

  /// <summary>Encode a relative exposure using the RDD 31 LogC3 curve at the stated EI.</summary>
  public static double EncodeLogC3(double exposure, int exposureIndex) {
    if (!double.IsFinite(exposure))
      throw new ArgumentOutOfRangeException(nameof(exposure));
    return _LogC3(exposureIndex).Encode(exposure);
  }

  /// <summary>Encode a relative scene-linear AWG4 component without clipping.</summary>
  public static double EncodeLogC4(double exposure) {
    if (!double.IsFinite(exposure))
      throw new ArgumentOutOfRangeException(nameof(exposure));
    return exposure >= _logC4T
      ? (Math.Log2(_LOGC4_A * exposure + 64) - 6) * _LOGC4_B / 14 + _LOGC4_C
      : (exposure - _logC4T) / _logC4S;
  }

  /// <summary>Decode a LogC4 component to relative scene-linear exposure.</summary>
  public static double DecodeLogC4(double encoded) {
    if (!double.IsFinite(encoded))
      throw new ArgumentOutOfRangeException(nameof(encoded));
    return encoded >= 0
      ? (Math.Pow(2, 14 * (encoded - _LOGC4_C) / _LOGC4_B + 6) - 64) / _LOGC4_A
      : encoded * _logC4S + _logC4T;
  }

  /// <summary>Expand, subtract black, white-balance and interpolate the CFA into linear sensor RGB.</summary>
  /// <remarks>Each missing component averages only available sites of that colour in the adjacent
  /// 3x3 neighbourhood. Known samples remain unchanged after linearization and white balance.</remarks>
  public static double[] DemosaicLinear(RawImage frame, double blackLevel, double redBalance, double blueBalance) {
    ArgumentNullException.ThrowIfNull(frame);
    if (!double.IsFinite(blackLevel) || blackLevel < 0)
      throw new ArgumentOutOfRangeException(nameof(blackLevel));
    if (!double.IsFinite(redBalance) || redBalance <= 0)
      throw new ArgumentOutOfRangeException(nameof(redBalance));
    if (!double.IsFinite(blueBalance) || blueBalance <= 0)
      throw new ArgumentOutOfRangeException(nameof(blueBalance));

    if (frame.Format != PixelFormat.Cfa16 || frame.CfaInfo is not { BitDepth: 12 or 13 } cfa)
      throw new InvalidDataException("ARRIRAW colour processing requires 12- or 13-bit CFA16 sensor codes.");

    var width = frame.Width;
    var height = frame.Height;
    var count = (long)width * height;
    if (width < 2 || height < 2 || count > Array.MaxLength / 3 || frame.PixelData.Length != count * 2)
      throw new InvalidDataException("Invalid ARRIRAW sensor raster dimensions or storage length.");

    ReadOnlySpan<byte> colours = cfa.Pattern switch {
      RawCfaPattern.Grbg => [1, 0, 2, 1],
      RawCfaPattern.Gbrg => [1, 2, 0, 1],
      RawCfaPattern.Bggr => [2, 1, 1, 0],
      RawCfaPattern.Rggb => [0, 1, 1, 2],
      _ => throw new InvalidDataException("Unknown ARRIRAW CFA phase."),
    };

    var linear = new double[(int)count];
    var maximum = (1 << cfa.BitDepth) - 1;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var index = y * width + x;
        var code = BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(index * 2));
        if (code > maximum)
          throw new InvalidDataException($"ARRIRAW photosite {index} exceeds its declared precision.");
        var gain = colours[(y & 1) * 2 + (x & 1)] switch { 0 => redBalance, 2 => blueBalance, _ => 1.0 };
        linear[index] = (ArrirawLinearization.Expand(code, cfa.BitDepth) - blackLevel) * gain;
      }

    var rgb = new double[(int)count * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var index = y * width + x;
        var known = colours[(y & 1) * 2 + (x & 1)];
        for (var channel = 0; channel < 3; ++channel) {
          if (channel == known) {
            rgb[index * 3 + channel] = linear[index];
            continue;
          }

          var sum = 0.0;
          var n = 0;
          for (var sy = Math.Max(0, y - 1); sy <= Math.Min(height - 1, y + 1); ++sy)
            for (var sx = Math.Max(0, x - 1); sx <= Math.Min(width - 1, x + 1); ++sx)
              if (colours[(sy & 1) * 2 + (sx & 1)] == channel) {
                sum += linear[sy * width + sx];
                ++n;
              }

          rgb[index * 3 + channel] = sum / n;
        }
      }

    return rgb;
  }

  /// <summary>Render legacy ALEV III codes as unclipped LogC3/AWG3 using a row-major calibration matrix.</summary>
  public static double[] RenderLogC3(RawImage frame, double redBalance, double blueBalance,
    ReadOnlySpan<double> sensorToWideGamut, int exposureIndex) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.CfaInfo is not { BitDepth: 12 })
      throw new InvalidDataException("RDD 31 LogC3 rendering requires 12-bit ARRIRAW.");
    _ValidateMatrix(sensorToWideGamut);
    var curve = _LogC3(exposureIndex);
    var rgb = DemosaicLinear(frame, 256, redBalance, blueBalance);
    var exposureScale = 0.18 * exposureIndex / (65535.0 * 4);
    for (var i = 0; i < rgb.Length; i += 3) {
      var (r, g, b) = _Transform(rgb, i, sensorToWideGamut);
      rgb[i] = curve.Encode(r * exposureScale);
      rgb[i + 1] = curve.Encode(g * exposureScale);
      rgb[i + 2] = curve.Encode(b * exposureScale);
    }
    return rgb;
  }

  /// <summary>Render ALEV 4 codes as unclipped LogC4/AWG4 using explicit camera calibration.</summary>
  /// <param name="frame">13-bit sensor mosaic.</param>
  /// <param name="blackLevel">Camera black level in expanded photosite units.</param>
  /// <param name="redBalance">Red white-balance gain.</param>
  /// <param name="blueBalance">Blue white-balance gain.</param>
  /// <param name="sensorToSceneAwg4">Row-major matrix including the conversion to relative scene-linear AWG4 exposure.</param>
  public static double[] RenderLogC4(RawImage frame, double blackLevel, double redBalance, double blueBalance,
    ReadOnlySpan<double> sensorToSceneAwg4) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.CfaInfo is not { BitDepth: 13 })
      throw new InvalidDataException("ALEV 4 LogC4 rendering requires 13-bit ARRIRAW.");
    _ValidateMatrix(sensorToSceneAwg4);
    var rgb = DemosaicLinear(frame, blackLevel, redBalance, blueBalance);
    for (var i = 0; i < rgb.Length; i += 3) {
      var (r, g, b) = _Transform(rgb, i, sensorToSceneAwg4);
      rgb[i] = EncodeLogC4(r);
      rgb[i + 1] = EncodeLogC4(g);
      rgb[i + 2] = EncodeLogC4(b);
    }
    return rgb;
  }

  private static void _ValidateMatrix(ReadOnlySpan<double> matrix) {
    if (matrix.Length != 9)
      throw new ArgumentException("ARRIRAW calibration requires a row-major 3x3 matrix.", nameof(matrix));
    foreach (var value in matrix)
      if (!double.IsFinite(value))
        throw new ArgumentException("ARRIRAW calibration coefficients must be finite.", nameof(matrix));
  }

  private static (double R, double G, double B) _Transform(double[] rgb, int index, ReadOnlySpan<double> matrix) {
    var r = rgb[index];
    var g = rgb[index + 1];
    var b = rgb[index + 2];
    return (matrix[0] * r + matrix[1] * g + matrix[2] * b,
      matrix[3] * r + matrix[4] * g + matrix[5] * b,
      matrix[6] * r + matrix[7] * g + matrix[8] * b);
  }
}
