using System;

namespace FileFormat.Dicom;

/// <summary>YCbCr to RGB as PS3.3 C.7.6.3.1.2 defines YBR_FULL and YBR_PARTIAL, at any sample precision.</summary>
internal static class DicomColor {

  // ITU-R BT.601 luma weights; the inverse matrix is derived from them exactly as PS3.3 does.
  private const double _KR = 0.299;
  private const double _KB = 0.114;
  private const double _KG = 1 - _KR - _KB;
  private const double _CR_TO_R = 2 * (1 - _KR);
  private const double _CB_TO_B = 2 * (1 - _KB);
  private const double _CB_TO_G = _KB * _CB_TO_B / _KG;
  private const double _CR_TO_G = _KR * _CR_TO_R / _KG;

  /// <summary>Full-range YCbCr planes to RGB planes, in place.</summary>
  public static void YbrFullToRgb(int[][] planes, int precision) {
    var maximum = (1 << precision) - 1;
    var half = 1 << (precision - 1);
    var (y, cb, cr) = (planes[0], planes[1], planes[2]);
    for (var i = 0; i < y.Length; ++i) {
      double luma = y[i];
      double blue = cb[i] - half;
      double red = cr[i] - half;
      y[i] = _Round(luma + _CR_TO_R * red, maximum);
      cb[i] = _Round(luma - _CB_TO_G * blue - _CR_TO_G * red, maximum);
      cr[i] = _Round(luma + _CB_TO_B * blue, maximum);
    }
  }

  /// <summary>One full-range YCbCr sample triple to RGB.</summary>
  public static (int R, int G, int B) YbrFullToRgb(int y, int cb, int cr, int precision) {
    var maximum = (1 << precision) - 1;
    var half = 1 << (precision - 1);
    double blue = cb - half;
    double red = cr - half;
    return (_Round(y + _CR_TO_R * red, maximum), _Round(y - _CB_TO_G * blue - _CR_TO_G * red, maximum), _Round(y + _CB_TO_B * blue, maximum));
  }

  /// <summary>One partial-range (studio swing: Y 16..235, chroma 16..240 at eight bits) YCbCr triple to RGB.</summary>
  public static (int R, int G, int B) YbrPartialToRgb(int y, int cb, int cr, int precision) {
    var maximum = (1 << precision) - 1;
    var scale = (double)(1 << precision) / 256;
    var luma = (y - 16 * scale) * 255.0 / 219.0;
    var blue = (cb - 128 * scale) * 255.0 / 224.0;
    var red = (cr - 128 * scale) * 255.0 / 224.0;
    return (_Round(luma + _CR_TO_R * red, maximum), _Round(luma - _CB_TO_G * blue - _CR_TO_G * red, maximum), _Round(luma + _CB_TO_B * blue, maximum));
  }

  private static int _Round(double value, int maximum) => Math.Clamp((int)Math.Floor(value + 0.5), 0, maximum);
}
