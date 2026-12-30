using System.Collections.Generic;

namespace FileFormat.Visio;

internal enum VisioRowType {
  Unknown, MoveTo, LineTo, ArcTo, EllipticalArcTo, Ellipse, InfiniteLine, NURBSTo, PolylineTo, SplineStart, SplineKnot,
  RelMoveTo, RelLineTo, RelEllipticalArcTo, RelCubBezTo, RelQuadBezTo
}

/// <summary>The points of a curve that are not in cells: those of <c>NURBS(…)</c> and <c>POLYLINE(…)</c>.</summary>
/// <param name="IsShareX">Whether the first number of a point counts widths of the shape instead of inches.</param>
/// <param name="IsShareY">Whether the second one counts heights.</param>
/// <param name="Points">The points; knots and weights are nought and one in polylines.</param>
/// <param name="LastKnot">The knot after the last one.</param>
/// <param name="Degree">The degree of the curve.</param>
internal sealed record VisioCurve(bool IsShareX, bool IsShareY, IReadOnlyList<(double X, double Y, double Knot, double Weight)> Points, double LastKnot = 0, int Degree = 0);

/// <summary>A step of an outline.</summary>
internal sealed record VisioRow(VisioRowType Type, VisioCells Cells) {

  /// <summary>The number by which old files find the same row of a master.</summary>
  public int Id { get; init; }

  public bool IsDeleted { get; init; }
  public VisioCurve? Curve { get; init; }

  /// <summary>Whether the curve is that of the same row of the master.</summary>
  public bool IsCurveOfMaster { get; init; }
}

/// <summary>A section of steps.</summary>
internal sealed class VisioGeometry {
  public bool IsDeleted { get; set; }
  public VisioCells Cells { get; } = new();
  public SortedDictionary<int, VisioRow> Rows { get; } = [];
}

/// <summary>A tabulator: where it stops the text, and 0 for left, 1 for middle, 2 for right and 3 for the decimal point.</summary>
internal readonly record struct VisioTab(double Position, int Alignment);

/// <summary>A number of characters with the look of one row.</summary>
internal readonly record struct VisioRun(int Count, int Row);

/// <summary>The characters of a shape.</summary>
/// <remarks>
/// Old files count bytes and leave the code page to the font, so their text is kept as bytes with the code
/// page still open; there every character of <see cref="Characters"/> is one byte.
/// </remarks>
internal sealed record VisioText(string Characters, bool IsBytes) {

  /// <summary>Stands for a field.</summary>
  public const char Field = '\uFFFC';

  /// <summary>Stands for a field among bytes.</summary>
  public const char OldField = '\u001E';
}

/// <summary>A picture or an object of another program.</summary>
/// <param name="Data">Its file, or an empty array where there is none to be read.</param>
/// <param name="IsObject">Whether it is an object rather than a picture.</param>
internal sealed record VisioForeign(byte[] Data, bool IsObject);

/// <summary>A shape as its file has it: nothing in it has been inherited yet.</summary>
internal sealed class VisioShape {
  public int Id { get; init; }
  public string Name { get; set; } = "";

  /// <summary>Which master the shape is an instance of, or null for that of the shape around it.</summary>
  public int? Master { get; set; }

  /// <summary>Which shape of the master, or null for its first one.</summary>
  public int? MasterShape { get; set; }

  public int? LineSheet { get; set; }
  public int? FillSheet { get; set; }
  public int? TextSheet { get; set; }

  /// <summary>Whether it is a line for the eye that never is on paper.</summary>
  public bool IsGuide { get; set; }

  public VisioCells Cells { get; } = new();
  public SortedDictionary<int, VisioGeometry> Geometries { get; } = [];

  /// <summary>Whether sections and rows of the master show through where the shape does not have them.</summary>
  public bool MergesRows { get; init; }

  public SortedDictionary<int, VisioCells> Characters { get; } = [];
  public SortedDictionary<int, VisioCells> Paragraphs { get; } = [];
  public SortedDictionary<int, IReadOnlyList<VisioTab>> Tabs { get; } = [];
  public SortedDictionary<int, VisioCells> GradientStops { get; } = [];
  public VisioText? Text { get; set; }

  /// <summary>Which characters have the look of which row; empty where the shape does not say.</summary>
  public List<VisioRun> CharacterRuns { get; } = [];
  public List<VisioRun> ParagraphRuns { get; } = [];
  public List<VisioRun> TabRuns { get; } = [];

  /// <summary>What the fields in the text show, one after the other.</summary>
  public List<string> Fields { get; } = [];

  public VisioForeign? Foreign { get; set; }
  public List<VisioShape> Children { get; } = [];
}

/// <summary>A style sheet: cells for lines, areas and text, each kind based on a sheet of its own.</summary>
internal sealed class VisioSheet {
  public int? LineSheet { get; set; }
  public int? FillSheet { get; set; }
  public int? TextSheet { get; set; }
  public VisioCells Cells { get; } = new();
  public VisioCells Characters { get; } = new();
  public VisioCells Paragraphs { get; } = new();
}

/// <summary>A page or a master.</summary>
internal sealed class VisioPage {
  public int Id { get; init; }
  public string Name { get; set; } = "";
  public bool IsBackground { get; set; }
  public int? Background { get; set; }
  public int? FillSheet { get; set; }
  public VisioCells Cells { get; } = new();
  public SortedDictionary<int, VisioCells> Layers { get; } = [];
  public List<VisioShape> Shapes { get; } = [];
}
