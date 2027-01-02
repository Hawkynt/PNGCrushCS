namespace FileFormat.Heightfield;

/// <summary>A named piece of data in a Leveller document.</summary>
/// <param name="Name">The name, 1 to 64 characters of Latin-1.</param>
/// <param name="Data">What the document has under that name, numbers in little-endian order.</param>
public sealed record LevellerTag(string Name, byte[] Data);
