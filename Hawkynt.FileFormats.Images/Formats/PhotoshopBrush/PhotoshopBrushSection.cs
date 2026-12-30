namespace FileFormat.PhotoshopBrush;

/// <summary>A section of version 6 and up besides the tips, kept as it is.</summary>
/// <param name="Key">
/// Four characters: <c>patt</c> has the patterns the brushes use as texture, <c>desc</c> the settings of the brushes and
/// <c>phry</c> their folders.
/// </param>
/// <param name="Data">What it holds.</param>
public sealed record PhotoshopBrushSection(string Key, byte[] Data);
