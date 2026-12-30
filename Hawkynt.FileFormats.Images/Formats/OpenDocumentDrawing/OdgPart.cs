namespace FileFormat.OpenDocumentDrawing;

/// <summary>One file of a package.</summary>
internal readonly record struct OdgPart(string Name, byte[] Data);
