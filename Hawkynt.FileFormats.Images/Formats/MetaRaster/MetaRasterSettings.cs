using System.Collections.Generic;

namespace FileFormat.MetaRaster;

/// <summary>How a raster is written.</summary>
public sealed record MetaRasterSettings {

  /// <summary>How the tiles are packed, or <c>null</c> for PNG where it can hold the samples and zlib where not.</summary>
  public MetaRasterCompression? Compression { get; init; }

  /// <summary>Columns of a tile; smaller where the raster is.</summary>
  public int PageWidth { get; init; } = 512;

  /// <summary>Rows of a tile; smaller where the raster is.</summary>
  public int PageHeight { get; init; } = 512;

  /// <summary>Whether every band gets tiles of its own.</summary>
  public bool IsSeparate { get; init; }

  /// <summary>How many rasters of the same size the samples hold, one after another.</summary>
  public int Slices { get; init; } = 1;

  /// <summary>Whether smaller copies are stored too, each half as wide and high, down to one tile.</summary>
  public bool HasOverviews { get; init; }

  /// <summary>Whether bare samples are stored with their high byte first.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>How well JPEG tiles are kept, 1 to 100.</summary>
  public int Quality { get; init; } = 85;

  /// <summary>The value that stands for no data.</summary>
  public double? NoData { get; init; }

  /// <summary>The colours of a raster of one band of bytes, four bytes each: red, green, blue, alpha.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Whether the bands are measurements, so that the last of two or four is no alpha.</summary>
  public bool IsMultispectral { get; init; }

  /// <summary>Where the raster lies: the smallest x and y and the largest ones.</summary>
  public IReadOnlyList<double>? BoundingBox { get; init; }

  /// <summary>The coordinate system as well-known text.</summary>
  public string? Projection { get; init; }
}
