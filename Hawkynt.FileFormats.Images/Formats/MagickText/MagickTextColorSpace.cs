namespace FileFormat.MagickText;

/// <summary>The colour spaces a pixel enumeration can name. The name in the file is the member's, in lower case.</summary>
public enum MagickTextColorSpace {
  /// <summary>None stated; taken for sRGB.</summary>
  Undefined,
  /// <summary>Adobe RGB (1998) primaries with the transfer function of sRGB.</summary>
  Adobe98,
  /// <summary>Cone responses of CIECAM02.</summary>
  Cat02Lms,
  /// <summary>CIE L*a*b* for D65; also called <c>lab</c>.</summary>
  CieLab,
  /// <summary>Cyan, magenta and yellow.</summary>
  Cmy,
  /// <summary>Cyan, magenta, yellow and black.</summary>
  Cmyk,
  /// <summary>Display P3.</summary>
  DisplayP3,
  /// <summary>Grey with the transfer function of sRGB.</summary>
  Gray,
  /// <summary>Hue, chroma and luma.</summary>
  Hcl,
  /// <summary>Hue, chroma and luma, kept within the gamut.</summary>
  Hclp,
  /// <summary>Hue, saturation and brightness.</summary>
  Hsb,
  /// <summary>Hue, saturation and intensity.</summary>
  Hsi,
  /// <summary>Hue, saturation and lightness.</summary>
  Hsl,
  /// <summary>Hue, saturation and value.</summary>
  Hsv,
  /// <summary>Hue, whiteness and blackness.</summary>
  Hwb,
  /// <summary>Jzazbz for a white of 10000 cd/m².</summary>
  Jzazbz,
  /// <summary>Lightness, chroma and hue of L*a*b*.</summary>
  Lch,
  /// <summary>The same as <see cref="Lch"/>.</summary>
  LchAb,
  /// <summary>Lightness, chroma and hue of L*u*v*.</summary>
  LchUv,
  /// <summary>Grey in linear light.</summary>
  LinearGray,
  /// <summary>Cone responses.</summary>
  Lms,
  /// <summary>Density of a film, logarithmic.</summary>
  Log,
  /// <summary>CIE L*u*v* for D65.</summary>
  Luv,
  /// <summary>Ohta's I1, I2, I3.</summary>
  Ohta,
  /// <summary>Oklab.</summary>
  Oklab,
  /// <summary>Lightness, chroma and hue of Oklab.</summary>
  Oklch,
  /// <summary>ProPhoto primaries with the transfer function of sRGB.</summary>
  ProPhoto,
  /// <summary>Luma and colour differences of ITU-R BT.601, over the full range.</summary>
  Rec601YCbCr,
  /// <summary>Luma and colour differences of ITU-R BT.709, over the full range.</summary>
  Rec709YCbCr,
  /// <summary>Linear light with the primaries of sRGB.</summary>
  Rgb,
  /// <summary>The same as <see cref="Rgb"/>.</summary>
  ScRgb,
  /// <summary>sRGB.</summary>
  Srgb,
  /// <summary>sRGB.</summary>
  Transparent,
  /// <summary>CIE xyY.</summary>
  XyY,
  /// <summary>CIE XYZ.</summary>
  Xyz,
  /// <summary>The same as <see cref="Rec601YCbCr"/>.</summary>
  YCbCr,
  /// <summary>The colour differences of SECAM.</summary>
  YDbDr,
  /// <summary>PhotoYCC.</summary>
  Ycc,
  /// <summary>The colour differences of NTSC.</summary>
  Yiq,
  /// <summary>The same as <see cref="Rec601YCbCr"/>.</summary>
  YPbPr,
  /// <summary>The colour differences of PAL.</summary>
  Yuv,
}
