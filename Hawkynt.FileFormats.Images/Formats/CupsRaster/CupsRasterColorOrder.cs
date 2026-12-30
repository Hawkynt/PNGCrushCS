namespace FileFormat.CupsRaster;

/// <summary>How the colours of a page follow each other.</summary>
public enum CupsRasterColorOrder {

  /// <summary>All colours of a pixel together.</summary>
  Chunked = 0,

  /// <summary>Within a line, all of the first colour, then all of the second.</summary>
  Banded = 1,

  /// <summary>The whole page in the first colour, then the whole page in the second.</summary>
  Planar = 2,
}
