using System;

namespace FileFormat.MagickText;

/// <summary>Converts the colour spaces of ImageMagick to sRGB, with its constants. All samples are 0 to 1.</summary>
internal static class MagickTextColors {

  private const double _EPSILON = 1.0e-12;
  private const double _CIE_EPSILON = 216.0 / 24389.0;
  private const double _CIE_K = 24389.0 / 27.0;

  // The white of D65.
  private const double _WHITE_X = 0.95047;
  private const double _WHITE_Y = 1.0;
  private const double _WHITE_Z = 1.08883;

  /// <summary>Whether the samples are sRGB, or grey with its transfer function, as they stand.</summary>
  public static bool IsSrgb(MagickTextColorSpace space)
    => space is MagickTextColorSpace.Srgb or MagickTextColorSpace.Transparent or MagickTextColorSpace.Undefined or MagickTextColorSpace.Gray;

  /// <summary>Converts one colour in place; the result may lie outside 0 to 1.</summary>
  public static void ToSrgb(MagickTextColorSpace space, Span<double> color) {
    if (space == MagickTextColorSpace.LinearGray) {
      color[0] = _Encode(color[0]);
      return;
    }

    var (x, y, z) = (color[0], color[1], color[2]);
    (color[0], color[1], color[2]) = space switch {
      MagickTextColorSpace.Cmy => (1 - x, 1 - y, 1 - z),
      MagickTextColorSpace.Cmyk => ((1 - x) * (1 - color[3]), (1 - y) * (1 - color[3]), (1 - z) * (1 - color[3])),
      MagickTextColorSpace.Rgb or MagickTextColorSpace.ScRgb => (_Encode(x), _Encode(y), _Encode(z)),

      MagickTextColorSpace.Adobe98 => _FromPrimaries(
        x, y, z,
        0.57666904291013050, 0.18555823790654630, 0.18822864623499470,
        0.29734497525053605, 0.62736356625546610, 0.07529145849399788,
        0.02703136138641234, 0.07068885253582723, 0.99133753683763880),
      MagickTextColorSpace.DisplayP3 => _FromPrimaries(
        x, y, z,
        0.4865709486482162, 0.26566769316909306, 0.1982172852343625,
        0.2289745640697488, 0.69173852183650640, 0.0792869140937450,
        0.0, 0.04511338185890264, 1.0439443689009760),
      MagickTextColorSpace.ProPhoto => _FromPrimaries(
        x, y, z,
        0.7977604896723027, 0.13518583717574031, 0.03134934958152480000,
        0.2880711282292934, 0.71184321781010140, 0.00008565396060525902,
        0.0, 0.0, 0.82510460251046010000),

      MagickTextColorSpace.Hcl => _FromHcl(x, y, z),
      MagickTextColorSpace.Hclp => _FromHclp(x, y, z),
      MagickTextColorSpace.Hsb or MagickTextColorSpace.Hsv => _FromHue(x, z * y, z - z * y),
      MagickTextColorSpace.Hsl => _FromHsl(x, y, z),
      MagickTextColorSpace.Hsi => _FromHsi(x, y, z),
      MagickTextColorSpace.Hwb => _FromHwb(x, y, z),

      MagickTextColorSpace.Xyz => _FromXyz(x, y, z),
      MagickTextColorSpace.XyY => _FromXyz(_Reciprocal(y) * z * x, z, _Reciprocal(y) * z * (1 - x - y)),
      MagickTextColorSpace.CieLab => _FromLab(100 * x, 255 * (y - 0.5), 255 * (z - 0.5)),
      MagickTextColorSpace.Lch or MagickTextColorSpace.LchAb => _FromLab(100 * x, 255 * (y - 0.5) * Math.Cos(Math.Tau * z), 255 * (y - 0.5) * Math.Sin(Math.Tau * z)),
      MagickTextColorSpace.Luv => _FromLuv(100 * x, 354 * y - 134, 262 * z - 140),
      MagickTextColorSpace.LchUv => _FromLuv(100 * x, 255 * (y - 0.5) * Math.Cos(Math.Tau * z), 255 * (y - 0.5) * Math.Sin(Math.Tau * z)),

      MagickTextColorSpace.Lms or MagickTextColorSpace.Cat02Lms => _FromXyz(
        1.096123820835514 * x - 0.278869000218287 * y + 0.182745179382773 * z,
        0.454369041975359 * x + 0.473533154307412 * y + 0.072097803717229 * z,
        -0.009627608738429 * x - 0.005698031216113 * y + 1.015325639954543 * z),
      MagickTextColorSpace.Oklab => _FromOklab(x, y - 0.5, z - 0.5),
      MagickTextColorSpace.Oklch => _FromOklab(x, y * Math.Cos(Math.Tau * z), y * Math.Sin(Math.Tau * z)),
      MagickTextColorSpace.Jzazbz => _FromJzazbz(x, y - 0.5, z - 0.5),

      MagickTextColorSpace.YCbCr or MagickTextColorSpace.YPbPr or MagickTextColorSpace.Rec601YCbCr => (
        0.99999999999914679361 * x - 1.2188941887145875e-06 * (y - 0.5) + 1.4019995886561440468 * (z - 0.5),
        0.99999975910502514331 * x - 0.34413567816504303521 * (y - 0.5) - 0.71413649331646789076 * (z - 0.5),
        1.00000124040004623180 * x + 1.77200006607230409200 * (y - 0.5) + 2.1453384174593273e-06 * (z - 0.5)),
      MagickTextColorSpace.Rec709YCbCr => (
        x + 1.574800 * (z - 0.5),
        x - 0.187324 * (y - 0.5) - 0.468124 * (z - 0.5),
        x + 1.855600 * (y - 0.5)),
      MagickTextColorSpace.YDbDr => (
        x + 9.2303716147657e-05 * (y - 0.5) - 0.52591263066186533 * (z - 0.5),
        x - 0.12913289889050927 * (y - 0.5) + 0.26789932820759876 * (z - 0.5),
        x + 0.66467905997895482 * (y - 0.5) - 7.9202543533108e-05 * (z - 0.5)),
      MagickTextColorSpace.Yiq => (
        x + 0.9562957197589482261 * (y - 0.5) + 0.6210244164652610754 * (z - 0.5),
        x - 0.2721220993185104464 * (y - 0.5) - 0.6473805968256950427 * (z - 0.5),
        x - 1.1069890167364901945 * (y - 0.5) + 1.7046149983646481374 * (z - 0.5)),
      MagickTextColorSpace.Yuv => (
        x - 3.945707070708279e-05 * (y - 0.5) + 1.1398279671717170825 * (z - 0.5),
        x - 0.3946101641414141437 * (y - 0.5) - 0.5805003156565656797 * (z - 0.5),
        x + 2.0319996843434342537 * (y - 0.5) - 4.813762626262513e-04 * (z - 0.5)),
      MagickTextColorSpace.Ohta => (
        x + (y - 0.5) - 0.66668 * (z - 0.5),
        x + 1.33333 * (z - 0.5),
        x - (y - 0.5) - 0.66668 * (z - 0.5)),

      // Photo CD puts zero at 156 and 137 of 255, and full intensity at 1388 of 1024.
      MagickTextColorSpace.Ycc => (
        _FromPhotoCd(1.3584 * x + 1.8215 * (z - 137.0 / 255)),
        _FromPhotoCd(1.3584 * x - 0.4302726 * (y - 156.0 / 255) - 0.9271435 * (z - 137.0 / 255)),
        _FromPhotoCd(1.3584 * x + 2.2179 * (y - 156.0 / 255))),
      MagickTextColorSpace.Log => (_Encode(_FromDensity(x)), _Encode(_FromDensity(y)), _Encode(_FromDensity(z))),
      _ => throw new ArgumentOutOfRangeException(nameof(space), space, null),
    };
  }

  private static double _Reciprocal(double value) => Math.Abs(value) >= _EPSILON ? 1 / value : value < 0 ? -1 / _EPSILON : 1 / _EPSILON;

  private static double _Encode(double value) => value <= 0.0031306684425005883 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;

  private static double _Decode(double value) => value <= 0.0404482362771076 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

  private static (double, double, double) _FromXyz(double x, double y, double z) => (
    _Encode(3.240969941904521 * x - 1.537383177570093 * y - 0.498610760293 * z),
    _Encode(-0.96924363628087 * x + 1.87596750150772 * y + 0.041555057407175 * z),
    _Encode(0.055630079696993 * x - 0.20397695888897 * y + 1.056971514242878 * z));

  private static (double, double, double) _FromPrimaries(
    double r, double g, double b,
    double xr, double xg, double xb, double yr, double yg, double yb, double zr, double zg, double zb) {
    (r, g, b) = (_Decode(r), _Decode(g), _Decode(b));
    return _FromXyz(xr * r + xg * g + xb * b, yr * r + yg * g + yb * b, zr * r + zg * g + zb * b);
  }

  /// <summary>A colour of the wheel with a chroma, above the lowest of its three samples.</summary>
  private static (double R, double G, double B) _FromHue(double hue, double chroma, double lowest) {
    var h = 6 * (hue - Math.Floor(hue));
    var high = lowest + chroma;
    var middle = lowest + chroma * (1 - Math.Abs(h % 2 - 1));
    return (int)h switch {
      1 => (middle, high, lowest),
      2 => (lowest, high, middle),
      3 => (lowest, middle, high),
      4 => (middle, lowest, high),
      5 => (high, lowest, middle),
      _ => (high, middle, lowest),
    };
  }

  private static double _Luma((double R, double G, double B) color) => 0.298839 * color.R + 0.586811 * color.G + 0.114350 * color.B;

  private static (double, double, double) _FromHcl(double hue, double chroma, double luma)
    => _FromHue(hue, chroma, luma - _Luma(_FromHue(hue, chroma, 0)));

  private static (double, double, double) _FromHclp(double hue, double chroma, double luma) {
    var lowest = luma - _Luma(_FromHue(hue, chroma, 0));
    if (lowest < 0)
      return _FromHue(hue, chroma * (luma / (luma - lowest)), 0);
    if (lowest + chroma <= 1)
      return _FromHue(hue, chroma, lowest);

    var part = (1 - luma) / (lowest + chroma - luma);
    return _FromHue(hue, chroma * part, 1 - part * chroma);
  }

  private static (double, double, double) _FromHsl(double hue, double saturation, double lightness) {
    var chroma = (lightness <= 0.5 ? 2 * lightness : 2 - 2 * lightness) * saturation;
    return _FromHue(hue, chroma, lightness - 0.5 * chroma);
  }

  private static (double, double, double) _FromHsi(double hue, double saturation, double intensity) {
    var h = 360 * (hue - Math.Floor(hue));
    var third = h < 120 ? 0 : h < 240 ? 1 : 2;
    h = (h - 120 * third) * (Math.PI / 180);
    var low = intensity * (1 - saturation);
    var high = intensity * (1 + saturation * Math.Cos(h) / Math.Cos(Math.PI / 3 - h));
    var middle = 3 * intensity - low - high;
    return third switch {
      0 => (high, middle, low),
      1 => (low, high, middle),
      _ => (middle, low, high),
    };
  }

  private static (double, double, double) _FromHwb(double hue, double whiteness, double blackness) {
    var v = 1 - blackness;
    var sector = (int)Math.Floor(6 * hue);
    var f = 6 * hue - sector;
    if ((sector & 1) != 0)
      f = 1 - f;

    var n = whiteness + f * (v - whiteness);
    return sector switch {
      1 => (n, v, whiteness),
      2 => (whiteness, v, n),
      3 => (whiteness, n, v),
      4 => (n, whiteness, v),
      5 => (v, whiteness, n),
      _ => (v, n, whiteness),
    };
  }

  private static (double, double, double) _FromLab(double l, double a, double b) {
    var y = (l + 16) / 116;
    return _FromXyz(_WHITE_X * Cube(y + a / 500), _WHITE_Y * (l > _CIE_K * _CIE_EPSILON ? y * y * y : l / _CIE_K), _WHITE_Z * Cube(y - b / 200));

    static double Cube(double value) => value * value * value > _CIE_EPSILON ? value * value * value : (116 * value - 16) / _CIE_K;
  }

  private static (double, double, double) _FromLuv(double l, double u, double v) {
    const double SUM = _WHITE_X + 15 * _WHITE_Y + 3 * _WHITE_Z;
    var y = l > _CIE_K * _CIE_EPSILON ? Math.Pow((l + 16) / 116, 3) : l / _CIE_K;
    var a = (52 * l * _Reciprocal(u + 13 * l * (4 * _WHITE_X / SUM)) - 1) / 3;
    var x = _Reciprocal(a + 1.0 / 3) * (y * (39 * l * _Reciprocal(v + 13 * l * (9 * _WHITE_Y / SUM)) - 5) + 5 * y);
    return _FromXyz(x, y, x * a - 5 * y);
  }

  private static (double, double, double) _FromOklab(double lightness, double a, double b) {
    var l = Cube(lightness + 0.3963377774 * a + 0.2158037573 * b);
    var m = Cube(lightness - 0.1055613458 * a - 0.0638541728 * b);
    var s = Cube(lightness - 0.0894841775 * a - 1.2914855480 * b);
    return (
      _Encode(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
      _Encode(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
      _Encode(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s));

    static double Cube(double value) => value * value * value;
  }

  private static (double, double, double) _FromJzazbz(double j, double a, double b) {
    const double WHITE_LUMINANCE = 10000;
    var g = j + 1.6295499532821566e-11;
    var intensity = g / (1 - 0.56 * (1 - g));
    var c = 0.138605043271539 * a + 0.0580473161561189 * b;
    var l = Light(intensity + c);
    var m = Light(intensity - c);
    var s = Light(intensity - 0.0960192420263189 * a - 0.811891896056039 * b);

    var z = Number(-0.0909828109828476 * l - 0.312728290523074 * m + 1.52276656130526 * s);
    var x = Number(z + (1.92422643578761 * l - 1.00479231259537 * m + 0.037651404030618 * s - z) / 1.15);
    var y = Number(x + (0.350316762094999 * l + 0.726481193931655 * m - 0.065384422948085 * s - x) / 0.66);
    return _FromXyz(x, y, z);

    static double Number(double value) => double.IsNaN(value) ? 0 : value;

    static double Light(double value) {
      var power = Math.Pow(value, 1 / (1.7 * 2523 / 32));
      return WHITE_LUMINANCE * Math.Pow((power - 3424.0 / 4096) / (2413.0 / 128 - 2392.0 / 128 * power), 1 / (2610.0 / 16384));
    }
  }

  private static double _FromPhotoCd(double value) => Math.Floor(Math.Clamp(1024 * value, 0, 1388) + 0.5) / 1388;

  /// <summary>Light of a density on film, with black and white where Cineon has them.</summary>
  private static double _FromDensity(double value) {
    const double BLACK = 95;
    const double WHITE = 685;
    const double FILM_GAMMA = 0.6;
    var code = value * 1024;
    if (code <= BLACK)
      return 0;
    if (code >= WHITE)
      return 1;

    var black = Math.Pow(10, (BLACK - WHITE) * 0.002 / FILM_GAMMA);
    return (Math.Pow(10, (code - WHITE) * 0.002 / FILM_GAMMA) - black) / (1 - black);
  }
}
