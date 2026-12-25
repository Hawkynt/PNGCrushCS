namespace FileFormat.AperioSvs;

/// <summary>One directory of an Aperio slide: a pyramid level or an associated picture.</summary>
/// <param name="Index">Where the directory stands in the file's chain, counting from 0.</param>
/// <param name="Role">What the directory holds.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Compression">The TIFF Compression tag's value (7 JPEG, 33003 or 33005 Aperio JPEG 2000, ...).</param>
/// <param name="TileWidth">Tile width, 0 for a stripped directory.</param>
/// <param name="TileHeight">Tile height, 0 for a stripped directory.</param>
/// <param name="Description">The directory's ImageDescription, empty when it has none.</param>
public sealed record AperioSvsImage(int Index, AperioSvsRole Role, int Width, int Height, int Compression, int TileWidth, int TileHeight, string Description) {

  /// <summary>Whether the directory is tiled.</summary>
  public bool IsTiled => this.TileWidth > 0 && this.TileHeight > 0;
}
