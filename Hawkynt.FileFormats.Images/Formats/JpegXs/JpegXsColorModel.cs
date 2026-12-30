namespace FileFormat.JpegXs;

/// <summary>What the components of a JPEG XS picture stand for.</summary>
public enum JpegXsColorModel {
  /// <summary>One component of brightness.</summary>
  Gray,
  /// <summary>Red, green and blue, then alpha when there is a fourth component.</summary>
  Rgb,
  /// <summary>Luma and two colour differences, then alpha when there is a fourth component.</summary>
  YCbCr,
  /// <summary>The four planes of a sensor mosaic, each half as wide and high as the picture.</summary>
  Bayer,
}
