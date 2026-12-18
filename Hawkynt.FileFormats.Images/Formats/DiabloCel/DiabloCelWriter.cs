namespace FileFormat.DiabloCel;

/// <summary>Writes Diablo CEL sprites: every frame with a frame header, groups as they are.</summary>
/// <remarks>Level tile frames are written in the ordinary encoding; the tile encodings need the level's MIN file to mean anything.</remarks>
public static class DiabloCelWriter {

  public static byte[] ToBytes(DiabloCelFile file) => DiabloSpriteWriter.ToBytes(file.Groups, file.Grouped, cl2: false);
}
