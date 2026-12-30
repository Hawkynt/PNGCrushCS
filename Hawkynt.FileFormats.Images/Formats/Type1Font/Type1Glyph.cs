using System.Collections.Generic;
using FileFormat.OpenTypeCff;

namespace FileFormat.Type1Font;

/// <summary>One glyph of a Type 1 font.</summary>
/// <param name="Name">Its name, by which encodings and accented characters find it.</param>
/// <param name="AdvanceWidth">How far it advances the pen, in font units.</param>
/// <param name="Contours">Each contour's points, starting on the curve; the contour closes back to its first point.</param>
public readonly record struct Type1Glyph(string Name, double AdvanceWidth, IReadOnlyList<IReadOnlyList<OpenTypeCffPoint>> Contours);
