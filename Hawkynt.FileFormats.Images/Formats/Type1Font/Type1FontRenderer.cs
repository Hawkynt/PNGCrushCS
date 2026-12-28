using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.OpenTypeCff;
using FileFormat.TrueType;

namespace FileFormat.Type1Font;

/// <summary>Draws a Type 1 font's glyphs on the sheet the other outline fonts are drawn on.</summary>
internal static class Type1FontRenderer {

  public static RawImage Render(Type1FontFile file) {
    var m = file.FontMatrix;
    var unitsPerEm = (int)Math.Clamp(Math.Round(1 / m[0]), 1, 1 << 20);
    var plain = m[1] == 0 && m[2] == 0 && m[4] == 0 && m[5] == 0 && m[0] == m[3] && Math.Abs(unitsPerEm * m[0] - 1) < 1e-6;
    if (!plain)
      unitsPerEm = 1000;

    return TrueTypeRenderer.RenderSheet(file.Glyphs.Count, unitsPerEm, (index, path, originX, originY, scale) => {
      foreach (var contour in file.Glyphs[index].Contours)
        OpenTypeCffRenderer.AddContour(path, plain ? contour : _Placed(contour, m), originX, originY, scale);
    });
  }

  /// <summary>A contour through a matrix that slants, stretches or shifts it, in thousandths of an em.</summary>
  private static OpenTypeCffPoint[] _Placed(IReadOnlyList<OpenTypeCffPoint> contour, IReadOnlyList<double> m)
    => contour.Select(p => new OpenTypeCffPoint(
      (m[0] * p.X + m[2] * p.Y + m[4]) * 1000,
      (m[1] * p.X + m[3] * p.Y + m[5]) * 1000,
      p.OnCurve)).ToArray();
}
