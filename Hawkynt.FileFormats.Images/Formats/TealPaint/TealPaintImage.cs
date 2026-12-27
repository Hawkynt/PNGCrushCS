namespace FileFormat.TealPaint;

/// <summary>One picture of a database: a run of tile records, layer after layer.</summary>
/// <param name="Title">The name after the tile and layer prefix, or the whole name of a single-record picture.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Depth">Bits per pixel of its first record.</param>
/// <param name="FirstRecord">Index of its first record.</param>
/// <param name="Columns">Tiles across; 1 for a single-record picture.</param>
/// <param name="Rows">Tiles down; 1 for a single-record picture.</param>
/// <param name="Layers">Layers drawn one over the other.</param>
/// <param name="Tiled">Whether its size comes from a tile name rather than the record.</param>
public sealed record TealPaintImage(string Title, int Width, int Height, int Depth, int FirstRecord, int Columns, int Rows, int Layers, bool Tiled) {

  /// <summary>The tile edge every tiled picture is cut at.</summary>
  public const int TileSize = 160;

  public int RecordCount => this.Columns * this.Rows * this.Layers;
}
