namespace FileFormat.TileSet;

/// <summary>How the tiles of a tile set are packed.</summary>
public enum TileFormat {

  /// <summary>PNG, which keeps every pixel.</summary>
  Png,

  /// <summary>JPEG, which has no transparency: tiles that need some are written as PNG.</summary>
  Jpeg,

  /// <summary>WebP without loss.</summary>
  WebP
}
