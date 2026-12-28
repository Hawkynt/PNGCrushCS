namespace FileFormat.CupsRaster;

/// <summary>What the colours of a page are, by the numbers of <c>cups_cspace_t</c>.</summary>
public enum CupsRasterColorSpace {
  /// <summary>Luminance of the device.</summary>
  W = 0,
  /// <summary>Red, green and blue of the device.</summary>
  Rgb = 1,
  /// <summary>Red, green, blue and opacity.</summary>
  Rgba = 2,
  /// <summary>Black ink.</summary>
  K = 3,
  /// <summary>Cyan, magenta and yellow.</summary>
  Cmy = 4,
  /// <summary>Yellow, magenta and cyan.</summary>
  Ymc = 5,
  /// <summary>Cyan, magenta, yellow and black.</summary>
  Cmyk = 6,
  /// <summary>Yellow, magenta, cyan and black.</summary>
  Ymck = 7,
  /// <summary>Black, cyan, magenta and yellow.</summary>
  Kcmy = 8,
  /// <summary>Black, cyan, magenta, yellow, light cyan and light magenta at one bit; <see cref="Kcmy"/> above.</summary>
  KcmyCm = 9,
  /// <summary>Gold, magenta, yellow and black.</summary>
  Gmck = 10,
  /// <summary>Gold, magenta, yellow and silver.</summary>
  Gmcs = 11,
  /// <summary>White ink.</summary>
  White = 12,
  /// <summary>Gold foil.</summary>
  Gold = 13,
  /// <summary>Silver foil.</summary>
  Silver = 14,
  /// <summary>CIE XYZ.</summary>
  CieXyz = 15,
  /// <summary>CIE L*a*b* under D65.</summary>
  CieLab = 16,
  /// <summary>Red, green and blue, with a fourth channel that is empty for true black.</summary>
  Rgbw = 17,
  /// <summary>Luminance with the curve of sRGB.</summary>
  Sw = 18,
  /// <summary>sRGB.</summary>
  Srgb = 19,
  /// <summary>Adobe RGB.</summary>
  AdobeRgb = 20,

  /// <summary>CIE L*a*b* meant for a printer of one colour; the 14 that follow are for two to fifteen.</summary>
  Icc1 = 32,
  Icc2, Icc3, Icc4, Icc5, Icc6, Icc7, Icc8, Icc9, IccA, IccB, IccC, IccD, IccE, IccF,

  /// <summary>One ink of the device; the 14 that follow have two to fifteen.</summary>
  Device1 = 48,
  Device2, Device3, Device4, Device5, Device6, Device7, Device8, Device9, DeviceA, DeviceB, DeviceC, DeviceD, DeviceE, DeviceF,
}
