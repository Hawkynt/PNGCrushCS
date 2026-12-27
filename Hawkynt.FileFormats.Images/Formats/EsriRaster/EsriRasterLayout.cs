namespace FileFormat.EsriRaster;

/// <summary>How the bands of a raster lie in its data file.</summary>
public enum EsriRasterLayout {

  /// <summary>Band interleaved by line (<c>BIL</c>): the first row of every band, then the second row of every band.</summary>
  Bil,

  /// <summary>Band interleaved by pixel (<c>BIP</c>): the first pixel of every band, then the second pixel of every band.</summary>
  Bip,

  /// <summary>Band sequential (<c>BSQ</c>): the whole first band, then the whole second band.</summary>
  Bsq,
}
