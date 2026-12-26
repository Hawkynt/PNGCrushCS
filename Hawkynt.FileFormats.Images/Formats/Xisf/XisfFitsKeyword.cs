namespace FileFormat.Xisf;

/// <summary>A <c>FITSKeyword</c> element: name, value and comment exactly as the header carries them.</summary>
public sealed record XisfFitsKeyword(string Name, string Value, string Comment);
