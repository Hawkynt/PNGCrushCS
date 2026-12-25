using System.Linq;

namespace FileFormat.DiabloCel;

/// <summary>Writes Diablo CEL sprites: every frame with a frame header, groups as they are.</summary>
/// <remarks>
/// A level tile CEL (one table, every frame a level frame) is written as the games store it: no
/// frame headers, each frame in its level type when its pixels have that type's shape, else in type 1.
/// </remarks>
public static class DiabloCelWriter {

  public static byte[] ToBytes(DiabloCelFile file) {
    System.ArgumentNullException.ThrowIfNull(file);
    if (!file.Grouped && file.Groups.Count == 1 && file.Groups[0].Count > 0 && file.Groups[0].All(f => f.LevelType != null && f.Width == 32 && f.Height == 32))
      return DiabloSpriteCodec.WriteTable(file.Groups[0].Select(f => DiabloSpriteCodec.EncodeLevel(f).Bytes).ToList());

    return DiabloSpriteWriter.ToBytes(file.Groups, file.Grouped, cl2: false);
  }
}
