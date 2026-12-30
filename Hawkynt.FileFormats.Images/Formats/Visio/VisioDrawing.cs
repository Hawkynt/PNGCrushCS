using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core.Vector;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Visio;

/// <summary>Turns a page into an OpenDocument drawing in memory, which there is a renderer for.</summary>
/// <remarks>
/// Lengths of the outlines are hundredths of a millimetre from the top left corner. How the cells translate is
/// converted from libvisio's <c>VSDContentCollector.cpp</c>; see the notice beside this file.
/// </remarks>
internal sealed partial class VisioDrawing {

  private const double _PerInch = OdgUnits.PerInch;
  private const int _MaximumDepth = 64;
  private const int _MaximumShapes = 1_000_000;

  private readonly VisioDocument _document;
  private readonly (double Width, double Height) _size;
  private readonly List<OdgNode> _shapes = [], _styles = [], _definitions = [];
  private readonly Dictionary<string, byte[]> _pictures = new(StringComparer.Ordinal);
  private readonly SortedSet<string> _notDrawn = new(StringComparer.Ordinal);
  private int _count;

  /// <summary>The page that is being drawn, which is one below the wanted one at times, and its scale.</summary>
  private VisioPage _page;
  private double _scale;

  private VisioDrawing(VisioDocument document, VisioPage page) {
    (this._document, this._page) = (document, page);
    var size = SizeOf(page);
    (this._size, this._scale) = ((size.Width, size.Height), size.Scale);
  }

  /// <summary>The size of a page on paper in inches, and what lengths on it are multiplied by for that.</summary>
  public static (double Width, double Height, double Scale) SizeOf(VisioPage page) {
    var drawing = page.Cells.Number(VisioCell.DrawingScale, 1);
    var scale = Math.Abs(drawing == 0 ? 1 : page.Cells.Number(VisioCell.PageScale, 1) / drawing);
    if (!(scale is > 1e-9 and < 1e9))
      scale = 1;

    var (width, height) = (page.Cells.Number(VisioCell.PageWidth, 8.5) * scale, page.Cells.Number(VisioCell.PageHeight, 11) * scale);
    if (!(width > 0 && height > 0 && width < 1e6 && height < 1e6))
      throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A page of {width} by {height} inches has no room for a drawing."));
    return (width, height, scale);
  }

  /// <summary>Makes the drawing of one page.</summary>
  public static (OdgDocument Document, IReadOnlyCollection<string> NotDrawn) Of(VisioDocument document, VisioPage page) {
    var drawing = new VisioDrawing(document, page);
    foreach (var layer in drawing._Below(page)) {
      (drawing._page, drawing._scale) = (layer, SizeOf(layer).Scale);

      // From inches with y pointing up to hundredths of a millimetre with y pointing down.
      var scale = drawing._scale * _PerInch;
      drawing._Shapes(layer.Shapes, null, new(scale, 0, 0, -scale, 0, drawing._size.Height * _PerInch), false, 0);
    }

    return (new(drawing._Assembled(), drawing._pictures), drawing._notDrawn);
  }

  /// <summary>A page and those behind it, the last of these first.</summary>
  private IReadOnlyList<VisioPage> _Below(VisioPage page) {
    var stack = new List<VisioPage> { page };
    while (stack[0].Background is { } id && this._document.Pages.Find(candidate => candidate.Id == id) is { } next && !stack.Contains(next))
      stack.Insert(0, next);
    return stack;
  }

  private OdgNode _Assembled() => OdgNode.Of("office:document", [("office:version", "1.3")],
    OdgNode.Of("office:styles", [], [.. this._definitions]),
    OdgNode.Of("office:automatic-styles", [], [
      OdgNode.Of("style:page-layout", [("style:name", "P")], OdgNode.Of("style:page-layout-properties", [("fo:page-width", _Length(this._size.Width)), ("fo:page-height", _Length(this._size.Height))])),
      .. this._styles
    ]),
    OdgNode.Of("office:master-styles", [], OdgNode.Of("style:master-page", [("style:name", "M"), ("style:page-layout-name", "P")])),
    OdgNode.Of("office:body", [], OdgNode.Of("office:drawing", [], OdgNode.Of("draw:page", [("draw:name", this._page.Name), ("draw:master-page-name", "M")], [.. this._shapes])))
  );

  private static string _Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

  /// <summary>A length in inches.</summary>
  private static string _Length(double inches) => _Number(inches) + "in";

  /// <summary>A length in hundredths of a millimetre.</summary>
  private static string _Millimetres(double hundredths) => _Number(hundredths / 100) + "mm";

  private static string _Percent(double share) => _Number(Math.Clamp(share, -100, 100) * 100) + "%";

  private static string _Colour(double colour) => $"#{(int)colour & 0xFFFFFF:x6}";

  #region shapes

  private void _Shapes(List<VisioShape> shapes, VisioLook? around, Matrix2D place, bool isMirrored, int depth) {
    if (depth > _MaximumDepth)
      return;

    for (var i = 0; i < shapes.Count; ++i) {
      var shape = shapes[i];
      if (shape.IsGuide)
        continue;
      if (++this._count > _MaximumShapes)
        throw new InvalidDataException("The drawing has more shapes than any drawing needs.");

      var look = new VisioLook(this._document, this._page, shape, around);
      var cells = look.Cells;
      var (width, height) = (cells.Number(VisioCell.Width, 0), cells.Number(VisioCell.Height, 0));
      var (flipX, flipY) = (cells.IsSet(VisioCell.FlipX), cells.IsSet(VisioCell.FlipY));
      var inside = Matrix2D.Translation(-cells.Number(VisioCell.LocPinX, width / 2), -cells.Number(VisioCell.LocPinY, height / 2))
        .Then(Matrix2D.Scaling(flipX ? -1 : 1, flipY ? -1 : 1))
        .Then(Matrix2D.Rotation(cells.Number(VisioCell.Angle, 0)))
        .Then(Matrix2D.Translation(cells.Number(VisioCell.PinX, 0), cells.Number(VisioCell.PinY, 0)))
        .Then(place);

      var layers = this._LayersOf(cells);
      var isSeen = layers.Count == 0 || layers.Any(layer => layer.Number(VisioCell.Visible, 1) != 0) && layers.Any(layer => layer.Number(VisioCell.Print, 1) != 0);
      var colour = layers.Count > 0 && layers[0].Number(VisioCell.Color) is { } first && layers.All(layer => layer.Number(VisioCell.Color) == first) ? layers[0].Number(VisioCell.Color) : null;
      if (isSeen) {
        this._Outline(look, width, height, inside, colour);
        this._Foreign(look, width, height, inside);
        this._NoteEffects(cells);
      }

      this._Shapes(shape.Children, look, inside, isMirrored != flipX, depth + 1);
      if (isSeen && !cells.IsSet(VisioCell.HideText))
        this._Text(look, width, height, inside, isMirrored != flipX, colour);
    }
  }

  private void _NoteEffects(VisioCells cells) {
    foreach (var (cell, name) in ((VisioCell, string)[])[(VisioCell.GlowSize, "glowing edges"), (VisioCell.SoftEdgesSize, "soft edges"), (VisioCell.ReflectionSize, "reflections"), (VisioCell.BevelTopType, "bevelled edges")])
      if (cells.IsSet(cell))
        this._notDrawn.Add(name);
  }

  /// <summary>The layers a shape is on.</summary>
  private List<VisioCells> _LayersOf(VisioCells cells) {
    var result = new List<VisioCells>();
    foreach (var number in (cells.Text(VisioCell.LayerMember) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
      if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && this._page.Layers.TryGetValue(index, out var layer))
        result.Add(layer);
    return result;
  }

  private void _Outline(VisioLook look, double width, double height, Matrix2D place, double? layerColour) {
    var cells = look.Cells;
    var hasArea = cells.Integer(VisioCell.FillPattern) != 0;
    var hasLine = cells.Integer(VisioCell.LinePattern, 1) != 0;
    if (!hasArea && !hasLine)
      return;

    var (areas, lines) = (new VisioPath(place), new VisioPath(place));
    var paper = place.Inverse is { } back
      ? ((double X, double Y)[])[back.Apply(0, 0), back.Apply(this._size.Width * _PerInch, 0), back.Apply(this._size.Width * _PerInch, this._size.Height * _PerInch), back.Apply(0, this._size.Height * _PerInch)]
      : [];
    foreach (var (section, rows) in look.Geometries) {
      if (section.IsSet(VisioCell.NoShow))
        continue;
      if (hasArea && !section.IsSet(VisioCell.NoFill))
        VisioOutline.Add(rows, areas, width, height, paper);
      if (hasLine && !section.IsSet(VisioCell.NoLine))
        VisioOutline.Add(rows, lines, width, height, paper);
    }

    var rounding = Math.Abs(cells.Number(VisioCell.Rounding, 0)) * this._scale * _PerInch;
    var hasShadow = cells.Integer(VisioCell.ShdwPattern) != 0;
    if (hasArea && !areas.IsEmpty) {
      var properties = this._Area(look, layerColour);
      properties["draw:stroke"] = "none";
      if (hasShadow)
        this._Shadow(cells, properties);
      this._Path(areas.ToData(true, rounding), properties);
      hasShadow = false;
    }

    if (hasLine && !lines.IsEmpty) {
      var properties = this._Line(cells, layerColour);
      properties["draw:fill"] = "none";
      if (hasShadow)
        this._Shadow(cells, properties);
      this._Path(lines.ToData(false, rounding), properties);
    }
  }

  private void _Path(string data, Dictionary<string, string> properties)
    => this._shapes.Add(OdgNode.Of("draw:path", [("draw:style-name", this._Style("graphic", OdgNode.OfProperties("style:graphic-properties", properties))), ("svg:d", data)]));

  /// <summary>Adds a style and says its name.</summary>
  private string _Style(string family, params OdgNode[] parts) {
    var name = "s" + this._styles.Count.ToString(CultureInfo.InvariantCulture);
    this._styles.Add(OdgNode.Of("style:style", [("style:name", name), ("style:family", family)], parts));
    return name;
  }

  /// <summary>Adds something styles refer to and says its name.</summary>
  private string _Define(string element, Dictionary<string, string> properties, params OdgNode[] parts) {
    var name = "d" + this._definitions.Count.ToString(CultureInfo.InvariantCulture);
    properties["draw:name"] = name;
    this._definitions.Add(OdgNode.OfProperties(element, properties, parts));
    return name;
  }

  #endregion

  #region lines

  private Dictionary<string, string> _Line(VisioCells cells, double? layerColour) {
    // The weight is one on paper, whatever the scale of the drawing.
    var width = Math.Clamp(cells.Number(VisioCell.LineWeight, 0.01), 0, 100);
    var (cap, join) = cells.Integer(VisioCell.LineCap) switch { 0 => ("round", "round"), 2 => ("square", "miter"), _ => ("butt", "miter") };
    var pattern = cells.Integer(VisioCell.LinePattern, 1);
    var properties = new Dictionary<string, string>(StringComparer.Ordinal) {
      ["draw:stroke"] = "solid",
      ["svg:stroke-width"] = _Length(width),
      ["svg:stroke-color"] = _Colour(layerColour ?? cells.Number(VisioCell.LineColor, 0)),
      ["svg:stroke-opacity"] = _Percent(1 - Math.Clamp(cells.Number(VisioCell.LineColorTrans, 0), 0, 1)),
      ["svg:stroke-linecap"] = cap,
      ["draw:stroke-linejoin"] = join
    };
    if (VisioLines.Dashes(pattern) is { } dashes) {
      properties["draw:stroke"] = "dash";
      properties["draw:stroke-dash"] = this._Define("draw:stroke-dash", new(StringComparer.Ordinal) {
        ["draw:style"] = "rect",
        ["draw:dots1"] = _Number(dashes.Count1), ["draw:dots1-length"] = _Percent(dashes.Length1),
        ["draw:dots2"] = _Number(dashes.Count2), ["draw:dots2-length"] = _Percent(dashes.Length2),
        ["draw:distance"] = _Percent(dashes.Gap)
      });
    } else if (pattern != 1)
      this._notDrawn.Add("line patterns of the drawing's own");

    foreach (var (cell, end) in ((VisioCell, string)[])[(VisioCell.BeginArrow, "start"), (VisioCell.EndArrow, "end")])
      if (cells.Integer(cell) is > 0 and var marker) {
        properties[$"draw:marker-{end}"] = this._Define("draw:marker", new(StringComparer.Ordinal) { ["svg:d"] = VisioLines.Marker(marker) });
        properties[$"draw:marker-{end}-width"] = _Length(VisioLines.MarkerWidth(marker, width));
        if (VisioLines.IsCentred(marker))
          properties[$"draw:marker-{end}-center"] = "true";
      }

    return properties;
  }

  private void _Shadow(VisioCells cells, Dictionary<string, string> properties) {
    // A shape without an offset of its own has the page's.
    var x = cells.Number(VisioCell.ShapeShdwOffsetX, 0) is var ownX && ownX != 0 ? ownX : this._page.Cells.Number(VisioCell.ShdwOffsetX, 0);
    var y = cells.Number(VisioCell.ShapeShdwOffsetY, 0) is var ownY && ownY != 0 ? ownY : this._page.Cells.Number(VisioCell.ShdwOffsetY, 0);
    properties["draw:shadow"] = "visible";
    properties["draw:shadow-offset-x"] = _Length(x);
    properties["draw:shadow-offset-y"] = _Length(-y);
    properties["draw:shadow-color"] = _Colour(cells.Number(VisioCell.ShdwForegnd, 0));
    properties["draw:shadow-opacity"] = _Percent(1 - Math.Clamp(cells.Number(VisioCell.ShdwForegndTrans, 0), 0, 1));
  }

  #endregion

  #region areas

  private Dictionary<string, string> _Area(VisioLook look, double? layerColour) {
    var cells = look.Cells;
    var pattern = cells.Integer(VisioCell.FillPattern);
    var fore = _Colour(layerColour ?? cells.Number(VisioCell.FillForegnd, 0));
    var back = _Colour(cells.Number(VisioCell.FillBkgnd, 0xFFFFFF));
    var foreOpacity = 1 - Math.Clamp(cells.Number(VisioCell.FillForegndTrans, 0), 0, 1);
    var backOpacity = 1 - Math.Clamp(cells.Number(VisioCell.FillBkgndTrans, 0), 0, 1);
    var properties = new Dictionary<string, string>(StringComparer.Ordinal);
    if (cells.IsSet(VisioCell.FillGradientEnabled) && look.GradientStops is { Count: >= 2 } stops)
      this._Gradient(cells, stops, properties);
    else if (pattern == 1 && look.ThemeRamp is { } ramp)
      this._Gradient(new VisioCells().Set(VisioCell.FillGradientDir, ramp.Angle == null ? 3 : 0).Set(VisioCell.FillGradientAngle, ramp.Angle ?? 0),
        [.. ramp.Stops.Select(stop => new VisioCells().Set(VisioCell.GradientStopPosition, stop.Offset).Set(VisioCell.GradientStopColor, stop.Colour))], properties);
    else
      switch (pattern) {
        case 1:
          Solid(fore, foreOpacity);
          break;
        case >= 2 and <= 24:
          var (style, turn, distance) = _Hatch(pattern);
          properties["draw:fill"] = "hatch";
          properties["draw:fill-hatch-name"] = this._Define("draw:hatch", new(StringComparer.Ordinal) { ["draw:style"] = style, ["draw:color"] = fore, ["draw:rotation"] = turn + "deg", ["draw:distance"] = _Length(distance) });
          properties["draw:fill-hatch-solid"] = backOpacity > 0 ? "true" : "false";
          properties["draw:fill-color"] = back;
          if (backOpacity > 0)
            properties["draw:opacity"] = _Percent(Math.Min(foreOpacity, backOpacity));
          break;
        case 26 or 29:
          Ramp("axial", pattern == 26 ? 90 : 0, (fore, foreOpacity), (back, backOpacity));
          break;
        case >= 25 and <= 34:
          Ramp("linear", pattern switch { 25 => 270, 27 => 90, 28 => 180, 31 => 225, 32 => 135, 33 => 315, 34 => 45, _ => 0 }, (back, backOpacity), (fore, foreOpacity));
          break;
        case 35:
          Ramp("rectangular", 0, (back, backOpacity), (fore, foreOpacity));
          break;
        case >= 36 and <= 40:
          Ramp("radial", 0, (back, backOpacity), (fore, foreOpacity), pattern switch { 36 => (0, 0), 37 => (1, 0), 38 => (0, 1), 39 => (1, 1), _ => (0.5, 0.5) });
          break;
        default:
          Solid(back, backOpacity);
          this._notDrawn.Add("fill patterns of the drawing's own");
          break;
      }

    return properties;

    void Solid(string colour, double opacity) {
      properties["draw:fill"] = "solid";
      properties["draw:fill-color"] = colour;
      properties["draw:opacity"] = _Percent(opacity);
    }

    void Ramp(string style, int angle, (string Colour, double Opacity) start, (string Colour, double Opacity) end, (double X, double Y)? centre = null)
      => this._Ramp(properties, style, angle, centre ?? (0.5, 0.5), [(0, start.Colour, start.Opacity), (1, end.Colour, end.Opacity)]);
  }

  /// <summary>The lines of a pattern: how many ways they go, how far they are turned, and how far apart they are in inches.</summary>
  private static (string Style, int Turn, double Distance) _Hatch(int pattern) => pattern switch {
    2 => ("single", 45, 0.1),
    3 => ("double", 0, 0.1),
    4 => ("double", 45, 0.1),
    5 => ("single", 315, 0.1),
    6 => ("single", 0, 0.1),
    7 => ("single", 90, 0.1),
    13 or 19 => ("single", 0, 0.05),
    14 or 20 => ("single", 90, 0.05),
    15 or 21 => ("single", 315, 0.05),
    16 or 22 => ("single", 45, 0.05),
    23 => ("double", 0, 0.05),
    _ => ("triple", 0, 0.05)
  };

  /// <summary>Fills with a ramp of colours, and one of opacities where one is needed.</summary>
  private void _Ramp(Dictionary<string, string> properties, string style, double angle, (double X, double Y) centre, IReadOnlyList<(double Offset, string Colour, double Opacity)> stops) {
    properties["draw:fill"] = "gradient";
    properties["draw:fill-gradient-name"] = this._Define("draw:gradient", Common(), [.. stops.Select(stop => OdgNode.Of("loext:gradient-stop", [("svg:offset", _Number(stop.Offset)), ("loext:color-value", stop.Colour)]))]);
    if (stops.Any(stop => stop.Opacity < 1))
      properties["draw:opacity-name"] = this._Define("draw:opacity", Common(), [.. stops.Select(stop => OdgNode.Of("loext:opacity-stop", [("svg:offset", _Number(stop.Offset)), ("svg:stop-opacity", _Percent(stop.Opacity))]))]);

    Dictionary<string, string> Common() => new(StringComparer.Ordinal) {
      ["draw:style"] = style, ["draw:angle"] = _Number(angle) + "deg", ["draw:cx"] = _Percent(centre.X), ["draw:cy"] = _Percent(centre.Y), ["draw:border"] = "0%"
    };
  }

  /// <summary>Where the ramps of <c>FillGradientDir</c> begin, as shares of the box.</summary>
  private static readonly (double X, double Y)[] _Origins = [
    (0.5, 0.5), (1, 1), (0, 1), (0.5, 0.5), (0.5, 1), (0.5, 0), (1, 0), (0, 0), (1, 1), (0, 1), (0.5, 0.5), (1, 0), (0, 0), (0.5, 0.5)
  ];

  /// <summary>The ramp of Visio 2013 on, with any number of colours.</summary>
  private void _Gradient(VisioCells cells, IReadOnlyList<VisioCells> rows, Dictionary<string, string> properties) {
    var direction = cells.Integer(VisioCell.FillGradientDir);
    var isLinear = direction <= 0 || direction >= _Origins.Length;
    var stops = rows
      .Select((row, index) => (Offset: Math.Clamp(row.Number(VisioCell.GradientStopPosition, (double)index / (rows.Count - 1)), 0, 1), Colour: _Colour(row.Number(VisioCell.GradientStopColor, 0)), Opacity: 1 - Math.Clamp(row.Number(VisioCell.GradientStopColorTrans, 0), 0, 1)))
      .OrderBy(stop => stop.Offset)
      .ToList();
    if (isLinear) {
      var angle = (90 - cells.Number(VisioCell.FillGradientAngle, Math.PI / 2) * 180 / Math.PI) % 360;
      this._Ramp(properties, "linear", angle < 0 ? angle + 360 : angle, (0.5, 0.5), stops);
      return;
    }

    // The first colour is in the middle, where the other file format has its last.
    stops.Reverse();
    this._Ramp(properties, "radial", 0, _Origins[direction], [.. stops.Select(stop => stop with { Offset = 1 - stop.Offset })]);
  }

  #endregion

  #region pictures

  private void _Foreign(VisioLook look, double width, double height, Matrix2D place) {
    if (look.Foreign is not { } foreign)
      return;

    var cells = look.Cells;
    var (x, y) = (cells.Number(VisioCell.ImgOffsetX, 0), cells.Number(VisioCell.ImgOffsetY, 0));
    var (across, up) = (cells.Number(VisioCell.ImgWidth, width), cells.Number(VisioCell.ImgHeight, height));
    if (!(across > 0 && up > 0))
      return;

    if (foreign.Data.Length == 0) {
      this._notDrawn.Add(foreign.IsObject ? "embedded objects without a picture" : "pictures of a kind that is not read, or that are not in the file");
      return;
    }

    // What of the picture lies in the shape.
    const double slack = 1e-6;
    var (left, bottom, right, top) = (Math.Max(x, 0), Math.Max(y, 0), Math.Min(x + across, width), Math.Min(y + up, height));
    var clip = "";
    if ((x < -slack || y < -slack || x + across > width + slack || y + up > height + slack) && right - left > slack && top - bottom > slack && OdgPicture.Read(foreign.Data) is { } picture) {
      var (ownWidth, ownHeight) = OdgPicture.SizeOf(picture);
      clip = $"rect({_Millimetres((y + up - top) / up * ownHeight)}, {_Millimetres((x + across - right) / across * ownWidth)}, {_Millimetres((bottom - y) / up * ownHeight)}, {_Millimetres((left - x) / across * ownWidth)})";
    } else
      (left, bottom, right, top) = (x, y, x + across, y + up);

    var properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["draw:stroke"] = "none", ["draw:fill"] = "none" };
    if (clip != "")
      properties["fo:clip"] = clip;

    var name = "p" + this._pictures.Count.ToString(CultureInfo.InvariantCulture);
    this._pictures[name] = foreign.Data;
    var (frameWidth, frameHeight) = ((right - left) * this._scale * _PerInch, (top - bottom) * this._scale * _PerInch);
    var back = 1 / (this._scale * _PerInch);
    this._Frame(new Matrix2D(back, 0, 0, -back, left, top).Then(place), frameWidth, frameHeight, this._Style("graphic", OdgNode.OfProperties("style:graphic-properties", properties)), OdgNode.Of("draw:image", [("xlink:href", name)]));
  }

  /// <summary>Puts a frame on the page, plainly where it is neither turned nor mirrored.</summary>
  private void _Frame(Matrix2D place, double width, double height, string style, OdgNode content) {
    var attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["draw:style-name"] = style, ["svg:width"] = _Millimetres(width), ["svg:height"] = _Millimetres(height) };
    if (Math.Abs(place.A - 1) < 1e-9 && Math.Abs(place.B) < 1e-9 && Math.Abs(place.C) < 1e-9 && Math.Abs(place.D - 1) < 1e-9)
      (attributes["svg:x"], attributes["svg:y"]) = (_Millimetres(place.E), _Millimetres(place.F));
    else
      attributes["draw:transform"] = $"matrix({Part(place.A)} {Part(place.B)} {Part(place.C)} {Part(place.D)} {_Millimetres(place.E)} {_Millimetres(place.F)})";
    this._shapes.Add(OdgNode.OfProperties("draw:frame", attributes, content));

    static string Part(double value) => value.ToString("0.##########", CultureInfo.InvariantCulture);
  }

  #endregion
}
