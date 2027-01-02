namespace FileFormat.Heightfield;

/// <summary>A block in the extended header of an HF2 heightfield.</summary>
/// <param name="Type">What the data are: <c>txt</c>, <c>xml</c> or <c>bin</c>.</param>
/// <param name="Name">The name, up to 16 characters.</param>
/// <param name="Data">The data, numbers in little-endian order.</param>
public sealed record Hf2Block(string Type, string Name, byte[] Data);
