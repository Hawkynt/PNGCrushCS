using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.TrueType;

namespace FileFormat.OpenTypeCff;

/// <summary>Draws an OpenType/CFF font's glyphs on the sheet a TrueType font is drawn on.</summary>
/// <remarks>
/// The layout, the scale and the fill rule are <see cref="TrueTypeRenderer"/>'s own, shared rather
/// than repeated; only the outline language differs. A Type 2 contour is cubic, so each pair of
/// off-curve points is one Bézier, and closing the contour is a straight line back to its start —
/// <c>closepath</c> as the Type 2 format implies it.
/// </remarks>
public static class OpenTypeCffRenderer {

  /// <summary>Draws the font's first glyphs, sixteen to a row.</summary>
  public static RawImage Render(OpenTypeCffFile file) {
    if (file.Glyphs == null)
      throw new InvalidDataException("A font with no glyphs read cannot be drawn.");

    return TrueTypeRenderer.RenderSheet(file.Glyphs.Count, file.UnitsPerEm, (index, path, originX, originY, scale) => {
      foreach (var contour in file.Glyphs[index].Contours)
        AddContour(path, contour, originX, originY, scale);
    });
  }

  /// <summary>Adds one cubic contour to a path, placed and scaled; shared with the tests' oracle drawing.</summary>
  internal static void AddContour(VectorPath path, IReadOnlyList<OpenTypeCffPoint> contour, double originX, double originY, double scale) {
    if (contour.Count == 0)
      return;

    if (!contour[0].OnCurve)
      throw new InvalidDataException("A cubic contour starts on the curve, and this one does not.");

    path.MoveTo(originX + contour[0].X * scale, originY - contour[0].Y * scale);
    for (var i = 1; i < contour.Count;) {
      var point = contour[i];
      if (point.OnCurve) {
        path.LineTo(originX + point.X * scale, originY - point.Y * scale);
        ++i;
        continue;
      }

      if (i + 2 >= contour.Count || contour[i + 1].OnCurve || !contour[i + 2].OnCurve)
        throw new InvalidDataException("A cubic contour's control points come in pairs before the point they curve to, and these do not.");

      var a = contour[i];
      var b = contour[i + 1];
      var c = contour[i + 2];
      path.CurveTo(
        originX + a.X * scale, originY - a.Y * scale,
        originX + b.X * scale, originY - b.Y * scale,
        originX + c.X * scale, originY - c.Y * scale);
      i += 3;
    }

    path.Close();
  }
}
