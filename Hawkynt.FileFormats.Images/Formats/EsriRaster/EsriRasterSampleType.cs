namespace FileFormat.EsriRaster;

/// <summary>What the numbers of a raster are, as its header's <c>PIXELTYPE</c> says.</summary>
public enum EsriRasterSampleType {

  /// <summary>Whole numbers from zero (<c>UNSIGNEDINT</c>).</summary>
  Unsigned,

  /// <summary>Whole numbers in two's complement (<c>SIGNEDINT</c>).</summary>
  Signed,

  /// <summary>Single-precision floating-point numbers (<c>FLOAT</c>).</summary>
  Float,
}
