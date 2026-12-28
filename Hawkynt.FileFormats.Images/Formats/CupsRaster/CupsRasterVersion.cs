namespace FileFormat.CupsRaster;

/// <summary>The three forms of a CUPS raster stream, named by its first word.</summary>
public enum CupsRasterVersion {

  /// <summary><c>RaSt</c>: headers of 420 bytes and plain lines, as CUPS 1.0 and 1.1 wrote it.</summary>
  V1 = 1,

  /// <summary><c>RaS2</c>: headers of 1796 bytes and packed lines; PWG raster is a subset of it.</summary>
  V2 = 2,

  /// <summary><c>RaS3</c>: headers of 1796 bytes and plain lines.</summary>
  V3 = 3,
}
