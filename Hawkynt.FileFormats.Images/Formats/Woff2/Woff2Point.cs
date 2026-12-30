namespace FileFormat.Woff2;

/// <summary>One point of an outline in whole font units, as <c>glyf</c> stores it.</summary>
internal readonly record struct Woff2Point(int X, int Y, bool OnCurve);
