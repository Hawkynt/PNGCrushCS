using FileFormat.DiabloCel;

namespace FileFormat.DiabloCl2;

/// <summary>Writes Diablo CL2 sprites: frame headers, fills for three or more equal indices, groups as they are.</summary>
public static class DiabloCl2Writer {

  public static byte[] ToBytes(DiabloCl2File file) => DiabloSpriteWriter.ToBytes(file.Groups, file.Grouped, cl2: true);
}
