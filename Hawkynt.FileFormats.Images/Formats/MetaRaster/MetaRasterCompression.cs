namespace FileFormat.MetaRaster;

/// <summary>How the tiles of a raster are packed. The names are those of the header.</summary>
public enum MetaRasterCompression {

  /// <summary>PNG files of 1 to 4 bands.</summary>
  Png,

  /// <summary>PNG files with the palette of the header.</summary>
  Ppng,

  /// <summary>JPEG files. Pixels that are zero in every band stay so.</summary>
  Jpeg,

  /// <summary>JPEG files where a tile is opaque, else PNG files.</summary>
  Jpng,

  /// <summary>Bare samples.</summary>
  None,

  /// <summary>Samples packed by zlib.</summary>
  Deflate,

  /// <summary>TIFF files.</summary>
  Tif,

  /// <summary>Esri's Limited Error Raster Compression.</summary>
  Lerc,

  /// <summary>Samples sorted by byte and packed by Zstandard.</summary>
  Zstd,

  /// <summary>Esri's QB3. Only read.</summary>
  Qb3,
}
