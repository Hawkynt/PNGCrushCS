using System;
using System.Collections.Generic;
using FileFormat.Core.Vector;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Reads <c>draw:transform</c>.</summary>
/// <remarks>
/// It looks like the attribute of SVG and is not: the steps apply in the order they are written,
/// angles are radians, and a positive one turns against the clock on the page. The programs that
/// write these files have always done so, whatever the standard says about it.
/// </remarks>
internal static class OdgTransform {

  public static Matrix2D Parse(string? value) {
    var result = Matrix2D.Identity;
    if (value == null)
      return result;

    var at = 0;
    while (value.IndexOf('(', at) is >= 0 and var open && value.IndexOf(')', open) is >= 0 and var close) {
      var name = value.AsSpan(at, open - at).Trim(" ,\t\r\n");
      var operands = value[(open + 1)..close].Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
      at = close + 1;
      result = result.Then(name switch {
        "rotate" => Matrix2D.Rotation(-Angle(0)),
        "skewX" => Matrix2D.SkewX(-Angle(0)),
        "skewY" => Matrix2D.SkewY(-Angle(0)),
        "scale" => Matrix2D.Scaling(Number(0, 1), operands.Length > 1 ? Number(1, 1) : Number(0, 1)),
        "translate" => Matrix2D.Translation(Length(0), Length(1)),
        "matrix" => new(Number(0, 1), Number(1, 0), Number(2, 0), Number(3, 1), Length(4), Length(5)),
        _ => Matrix2D.Identity
      });

      double Angle(int index) => index < operands.Length ? OdgUnits.Angle(operands[index], 1) ?? 0 : 0;
      double Number(int index, double otherwise) => index < operands.Length ? OdgUnits.Number(operands[index]) ?? otherwise : otherwise;
      double Length(int index) => index < operands.Length ? OdgUnits.Length(operands[index], 0) : 0;
    }

    return result;
  }
}
