using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Draws a page.</summary>
/// <remarks>
/// Lengths are hundredths of a millimetre throughout; only the painter knows of pixels. Where the
/// standard leaves something open, this follows LibreOffice; see the notice beside this file.
/// </remarks>
internal sealed partial class OdgRenderer {

  private readonly OdgDocument _document;
  private readonly EmfFaces _faces;
  private readonly Dictionary<string, RawImage?> _pictures = new(StringComparer.Ordinal);
  private readonly SortedSet<string> _notDrawn = new(StringComparer.Ordinal);
  private readonly Dictionary<string, string> _fields;
  private OdgStyles _styles;
  private int _drawn;

  /// <summary>Whether the last shape was a frame with nothing in it that can be drawn.</summary>
  private bool _isMissing;

  private OdgRenderer(OdgDocument document, EmfSurface surface, int page) {
    (this._document, this._faces, this._styles) = (document, surface.Faces, document.MasterStyles);
    this._fields = new(StringComparer.Ordinal) {
      ["text:page-number"] = (page + 1).ToString(CultureInfo.InvariantCulture),
      ["text:page-count"] = document.Pages.Count.ToString(CultureInfo.InvariantCulture),
      ["text:title"] = document.Texts.FirstOrDefault(text => text.Keyword == "Title").Text ?? "",
      ["text:sheet-name"] = document.Pages[page]["draw:name"] ?? ""
    };
  }

  /// <summary>Draws a page, on nothing but what the page itself has for a ground.</summary>
  /// <param name="document">The drawing.</param>
  /// <param name="index">Which of its pages.</param>
  /// <returns>
  /// The picture, whose empty places are clear white; the kinds of things on the page that are not
  /// drawn; and whether anything is.
  /// </returns>
  public static (RawImage Picture, IReadOnlyCollection<string> NotDrawn, bool HasContent) Render(OdgDocument document, int index) {
    var page = document.Pages[index];
    var (pixelWidth, pixelHeight) = document.SizeOf(page);
    var layout = document.LayoutOf(page);
    var surface = new EmfSurface(pixelWidth, pixelHeight, new(255, 255, 255, 0));
    var painter = new OdgPainter(surface, Matrix2D.Scaling(pixelWidth / layout.Width, pixelHeight / layout.Height));
    var renderer = new OdgRenderer(document, surface, index);
    renderer._Page(page, layout, painter);
    return (surface.ToRawImage(), renderer._notDrawn, renderer._drawn > 0);
  }

  private void _Page(OdgNode page, (double Width, double Height, double Left, double Top, double Right, double Bottom) layout, OdgPainter painter) {
    var master = this._document.MasterOf(page);
    var own = this._document.PageStyles.Resolve("drawing-page", page["draw:style-name"]);
    var common = this._document.MasterStyles.Resolve("drawing-page", master?["draw:style-name"]);
    if (own.Page.GetValueOrDefault("presentation:background-visible") != "false") {
      var isOwn = own.Page.GetValueOrDefault("draw:fill") is not (null or "none");
      var ground = isOwn ? own : common;
      var styles = isOwn ? this._document.PageStyles : this._document.MasterStyles;
      if (ground.Page.GetValueOrDefault("draw:fill") is not (null or "none")) {
        var area = new EmfPath();
        if (common.Page.GetValueOrDefault("draw:background-size") == "full")
          area.AddRectangle(0, 0, layout.Width, layout.Height);
        else
          area.AddRectangle(layout.Left, layout.Top, layout.Width - layout.Left - layout.Right, layout.Height - layout.Top - layout.Bottom);

        this._styles = styles;
        if (this._PaintOf(ground.Page, area, Matrix2D.Identity, painter, null) is { } paint) {
          painter.Fill(area, Matrix2D.Identity, FillRule.NonZero, paint);
          painter.IsOnDark = _IsDark(ground.Page);
          ++this._drawn;
        }
      }
    }

    if (own.Page.GetValueOrDefault("presentation:background-objects-visible") != "false") {
      this._styles = this._document.MasterStyles;
      foreach (var shape in master?.Children ?? [])
        // What a master shows only for its own pages to fill in is not on them.
        if (shape["presentation:placeholder"] != "true" && !this._IsSwitchedOff(shape, own))
          this._Shape(shape, Matrix2D.Identity, painter);
    }

    this._styles = this._document.PageStyles;
    foreach (var shape in page.Children)
      this._Shape(shape, Matrix2D.Identity, painter);
  }

  /// <summary>Whether a field of the master, such as the page's number, is not wanted on a page.</summary>
  private bool _IsSwitchedOff(OdgNode shape, OdgStyle page) => shape["presentation:class"] switch {
    "header" => page.Page.GetValueOrDefault("presentation:display-header") != "true",
    "footer" => page.Page.GetValueOrDefault("presentation:display-footer") != "true",
    "page-number" => page.Page.GetValueOrDefault("presentation:display-page-number") != "true",
    "date-time" => page.Page.GetValueOrDefault("presentation:display-date-time") != "true",
    _ => false
  };

  /// <summary>Whether text without a colour is white on such an area rather than black.</summary>
  private bool _IsDark(IReadOnlyDictionary<string, string> properties) => (properties.GetValueOrDefault("draw:fill") ?? "solid") switch {
    "solid" => OdgUnits.Colour(properties.GetValueOrDefault("draw:fill-color")) is { } colour && _IsDark(colour),
    "gradient" => this._styles.Find("draw:gradient", properties.GetValueOrDefault("draw:fill-gradient-name")) is { } gradient
      && _IsDark(EmfColours.Mix(OdgUnits.Colour(gradient["draw:start-color"]) ?? Rgba32.Black, OdgUnits.Colour(gradient["draw:end-color"]) ?? Rgba32.Black, 0.5)),
    "hatch" => properties.GetValueOrDefault("draw:fill-hatch-solid") == "true" && OdgUnits.Colour(properties.GetValueOrDefault("draw:fill-color")) is { } ground && _IsDark(ground),
    _ => false
  };

  private static readonly Rgba32 _DefaultFill = new(0x72, 0x9F, 0xCF, 255);

  /// <summary>LibreOffice's measure for it: the luminance of the guidelines for readable web pages.</summary>
  private static bool _IsDark(Rgba32 colour) {
    // The colour shapes have when nobody chose one counts as light, though it is just below the bound.
    if (colour == _DefaultFill)
      return false;

    return 0.2126 * Linear(colour.R) + 0.7152 * Linear(colour.G) + 0.0722 * Linear(colour.B) <= 87 / 255.0;

    static double Linear(byte channel) => channel / 255.0 is var share && share <= 0.03928 ? share / 12.92 : Math.Pow((share + 0.055) / 1.055, 2.4);
  }

  /// <summary>What a shape's style comes to.</summary>
  private OdgStyle _StyleOf(OdgNode shape) {
    var style = shape["presentation:style-name"] is { } presentation
      ? this._styles.Resolve("presentation", presentation)
      : this._styles.Resolve("graphic", shape["draw:style-name"]);
    return shape["draw:text-style-name"] is { } text ? _WithText(style, this._styles.Resolve("paragraph", text)) : style;
  }

  /// <summary>Lays what a paragraph style says of text over a shape's style, but not what it says of areas.</summary>
  private static OdgStyle _WithText(OdgStyle shape, OdgStyle text) {
    var result = text.Over(shape);
    result.Graphic.Clear();
    foreach (var (name, value) in shape.Graphic)
      result.Graphic[name] = value;
    return result;
  }

  private void _Shape(OdgNode shape, Matrix2D outer, OdgPainter painter) {
    if (this._document.IsHidden(shape["draw:layer"]) || shape["draw:display"] is "none" or "screen")
      return;

    painter.Surface.CountRecord();
    switch (shape.Name) {
      case "draw:g" or "draw:a":
        foreach (var child in shape.Children)
          this._Shape(child, outer, painter);
        break;
      case "draw:rect" or "draw:line" or "draw:polyline" or "draw:polygon" or "draw:regular-polygon" or "draw:path" or "draw:circle" or "draw:ellipse" or "draw:connector" or "draw:caption" or "draw:measure" or "draw:frame" or "draw:custom-shape" or "draw:image" or "draw:text-box" or "draw:object" or "draw:object-ole": {
        var style = this._StyleOf(shape);
        if (style.Graphic.GetValueOrDefault("draw:shadow") == "visible")
          this._Shadow(shape, style, outer, painter);

        if (!painter.IsSilhouette && OdgUnits.Length(style.Graphic.GetValueOrDefault("loext:glow-radius"), 0) is > 0 and var glow) {
          var colour = OdgUnits.Colour(style.Graphic.GetValueOrDefault("loext:glow-color")) ?? Rgba32.White;
          painter.Glow(colour.WithOpacity(1 - OdgUnits.Percent(style.Graphic.GetValueOrDefault("loext:glow-transparency"), 0)), glow, light => this._Draw(shape, style, outer, light));
        }

        this._isMissing = false;
        if (!painter.IsSilhouette && OdgUnits.Length(style.Graphic.GetValueOrDefault("loext:softedge-radius"), 0) is > 0 and var edge)
          painter.Fade(edge, soft => this._Draw(shape, style, outer, soft));
        else
          this._Draw(shape, style, outer, painter);

        if (!this._isMissing)
          ++this._drawn;
        if (OdgUnits.Length(style.Graphic.GetValueOrDefault("loext:glow-text-radius"), 0) > 0)
          this._notDrawn.Add("glowing text");
        break;
      }
      case "dr3d:scene":
        this._notDrawn.Add("three-dimensional scenes");
        break;
      case "draw:control":
        this._notDrawn.Add("form controls");
        break;
      case "draw:plugin" or "draw:applet" or "draw:floating-frame":
        this._notDrawn.Add("embedded programs");
        break;
    }
  }

  private void _Shadow(OdgNode shape, OdgStyle style, Matrix2D outer, OdgPainter painter) {
    if (painter.IsSilhouette)
      return;

    var graphic = style.Graphic;
    var offset = (OdgUnits.Length(graphic.GetValueOrDefault("draw:shadow-offset-x"), 300), OdgUnits.Length(graphic.GetValueOrDefault("draw:shadow-offset-y"), 300));
    var opacity = OdgUnits.Percent(graphic.GetValueOrDefault("draw:shadow-opacity")) ?? 1 - OdgUnits.Percent(graphic.GetValueOrDefault("draw:shadow-transparency"), 0);
    var colour = (OdgUnits.Colour(graphic.GetValueOrDefault("draw:shadow-color")) ?? new Rgba32(128, 128, 128, 255)).WithOpacity(opacity);
    painter.Shadow(offset, colour, OdgUnits.Length(graphic.GetValueOrDefault("loext:shadow-blur"), 0), shadow => this._Draw(shape, style, outer, shadow));
  }

  /// <summary>Where a shape lies and how large it is; its own coordinates begin at its top left corner.</summary>
  private static (double Width, double Height, Matrix2D Place) _BoxOf(OdgNode shape, Matrix2D outer) {
    var place = Matrix2D.Translation(OdgUnits.Length(shape["svg:x"], 0), OdgUnits.Length(shape["svg:y"], 0)).Then(OdgTransform.Parse(shape["draw:transform"])).Then(outer);
    return (OdgUnits.Length(shape["svg:width"], 0), OdgUnits.Length(shape["svg:height"], 0), place);
  }

  private void _Draw(OdgNode shape, OdgStyle style, Matrix2D outer, OdgPainter painter) {
    var (width, height, place) = _BoxOf(shape, outer);
    var path = new EmfPath();
    switch (shape.Name) {
      case "draw:rect": {
        var corner = OdgUnits.Length(shape["draw:corner-radius"], 0);
        _Rectangle(path, width, height, OdgUnits.Length(shape["svg:rx"], corner), OdgUnits.Length(shape["svg:ry"], corner));
        this._Outline(path, true, style, place, painter);
        this._Text(shape, style, (0, 0, width, height), place, painter);
        break;
      }
      case "draw:circle" or "draw:ellipse": {
        // The centre and the radii may be given instead of the box.
        if (shape["svg:width"] == null) {
          var (rx, ry) = (OdgUnits.Length(shape["svg:r"] ?? shape["svg:rx"], 0), OdgUnits.Length(shape["svg:r"] ?? shape["svg:ry"], 0));
          (width, height) = (2 * rx, 2 * ry);
          place = Matrix2D.Translation(OdgUnits.Length(shape["svg:cx"], 0) - rx, OdgUnits.Length(shape["svg:cy"], 0) - ry).Then(place);
        }

        path = OdgPaths.Ellipse(shape["draw:kind"], shape["draw:start-angle"], shape["draw:end-angle"], width, height);
        this._Outline(path, shape["draw:kind"] != "arc", style, place, painter);
        this._Text(shape, style, _BoundsOf(path) ?? (0, 0, width, height), place, painter);
        break;
      }
      case "draw:line": {
        var (x1, y1, x2, y2) = (OdgUnits.Length(shape["svg:x1"], 0), OdgUnits.Length(shape["svg:y1"], 0), OdgUnits.Length(shape["svg:x2"], 0), OdgUnits.Length(shape["svg:y2"], 0));
        path.AddPolygon([(x1, y1), (x2, y2)], false);
        this._Outline(path, false, style, place, painter);

        // Text runs along the line.
        var length = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        this._Text(shape, style, (0, 0, length, 0), Matrix2D.Rotation(Math.Atan2(y2 - y1, x2 - x1)).Then(Matrix2D.Translation(x1, y1)).Then(place), painter);
        break;
      }
      case "draw:polyline" or "draw:polygon": {
        var points = OdgPaths.FromPoints(shape["draw:points"], shape.Name == "draw:polygon");
        path.Append(points, OdgPaths.FromViewBox(shape["svg:viewBox"], width, height, points));
        this._Outline(path, shape.Name == "draw:polygon", style, place, painter);
        this._Text(shape, style, (0, 0, width, height), place, painter);
        break;
      }
      case "draw:regular-polygon":
        path = OdgPaths.Regular((int)(OdgUnits.Number(shape["draw:corners"]) ?? 3), shape["draw:concave"] == "true" ? OdgUnits.Percent(shape["draw:sharpness"], 0) : null, width, height);
        this._Outline(path, true, style, place, painter);
        this._Text(shape, style, (0, 0, width, height), place, painter);
        break;
      case "draw:path":
        this._Path(shape["svg:d"], OdgPaths.FromViewBox(shape["svg:viewBox"], width, height, OdgPaths.FromData(shape["svg:d"], Matrix2D.Identity, this._document.StaysAfterClosing)).Then(place), style, painter);
        this._Text(shape, style, (0, 0, width, height), place, painter);
        break;
      case "draw:connector":
        this._Connector(shape, style, outer, painter);
        break;
      case "draw:caption":
        this._Caption(shape, style, width, height, place, painter);
        break;
      case "draw:measure":
        this._Measure(shape, style, place, painter);
        break;
      case "draw:custom-shape":
        this._CustomShape(shape, style, width, height, place, painter);
        break;
      default:
        this._Frame(shape, style, width, height, place, painter);
        break;
    }
  }

  private static void _Rectangle(EmfPath path, double width, double height, double rx, double ry) {
    if (rx > 0 && ry > 0)
      path.AddRoundRectangle(0, 0, width, height, 2 * rx, 2 * ry);
    else
      path.AddRectangle(0, 0, width, height);
  }

  private static (double Left, double Top, double Right, double Bottom)? _BoundsOf(EmfPath path, Matrix2D? place = null) {
    // Fine enough for shapes of a few hundredths of a millimetre.
    var flat = path.Flatten(place ?? Matrix2D.Identity);
    return flat.Bounds is { } box ? (box.MinX, box.MinY, box.MaxX, box.MaxY) : null;
  }

  /// <summary>Fills a path and draws its edge.</summary>
  private void _Outline(EmfPath path, bool isArea, OdgStyle style, Matrix2D place, OdgPainter painter, bool hasNone = false) {
    if (path.IsEmpty)
      return;

    if (isArea && this._PaintOf(style.Graphic, path, place, painter, null, hasNone) is { } paint)
      painter.Fill(path.AllClosed(), place, FillRule.EvenOdd, paint);
    if (this._LineOf(style.Graphic, painter, hasNone) is { } line)
      painter.Stroke(path, place, line);
  }

  /// <summary>Draws a path given as text; only its closed figures have an area.</summary>
  private void _Path(string? data, Matrix2D place, OdgStyle style, OdgPainter painter) {
    // Curves are cut into lines at the size they are seen at.
    var path = OdgPaths.FromData(data, place.Then(painter.Page), this._document.StaysAfterClosing);
    if (path.IsEmpty || painter.Page.Inverse is not { } back)
      return;

    if (path.Verbs.Contains(EmfPath.Verb.Close) && this._PaintOf(style.Graphic, path, back, painter, null) is { } paint)
      painter.Fill(_ClosedOf(path), back, FillRule.EvenOdd, paint);
    if (this._LineOf(style.Graphic, painter) is { } line)
      painter.Stroke(path, back, line);
  }

  /// <summary>The closed figures of a path of lines.</summary>
  private static EmfPath _ClosedOf(EmfPath path) {
    var result = new EmfPath();
    foreach (var (xs, ys, closed) in path.Flatten(Matrix2D.Identity).SubPaths)
      if (closed)
        result.AddPolygon([.. Enumerable.Range(0, xs.Length).Select(i => (xs.Span[i], ys.Span[i]))]);
    return result;
  }

  private void _Connector(OdgNode shape, OdgStyle style, Matrix2D outer, OdgPainter painter) {
    var place = OdgTransform.Parse(shape["draw:transform"]).Then(outer);
    var (from, to) = ((X: OdgUnits.Length(shape["svg:x1"], 0), Y: OdgUnits.Length(shape["svg:y1"], 0)), (X: OdgUnits.Length(shape["svg:x2"], 0), Y: OdgUnits.Length(shape["svg:y2"], 0)));
    if (shape["svg:d"] is { Length: > 0 } data)
      // The path counts from the page's corner, whatever the view box says.
      this._Path(data, place, _Open(style), painter);
    else {
      var route = _Route(shape["draw:type"], from, to, Leaves("start"), Leaves("end"));
      var path = new EmfPath();
      path.MoveTo(from);
      if (shape["draw:type"] == "curve") {
        const double handle = 0.5522847498307936;
        var last = from;
        for (var i = 1; i < route.Count - 1; ++i) {
          var (corner, next) = (route[i], i == route.Count - 2 ? to : ((route[i].X + route[i + 1].X) / 2, (route[i].Y + route[i + 1].Y) / 2));
          path.CurveTo(Towards(last, corner), Towards(next, corner), next);
          last = next;
        }

        static (double, double) Towards((double X, double Y) point, (double X, double Y) corner) => (point.X + (corner.X - point.X) * handle, point.Y + (corner.Y - point.Y) * handle);
      } else
        foreach (var point in route.Skip(1))
          path.LineTo(point);

      this._Outline(path, false, style, place, painter);
    }

    this._Text(shape, style, (Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Max(from.X, to.X), Math.Max(from.Y, to.Y)), place, painter);
    return;

    // The first four glue points of a shape are the middles of its sides.
    (int X, int Y)? Leaves(string end) => shape[$"draw:{end}-shape"] == null ? null : shape[$"draw:{end}-glue-point"] switch { "0" => (0, -1), "1" => (1, 0), "2" => (0, 1), "3" => (-1, 0), _ => null };
  }

  /// <summary>The corners of a connector the document gives no path for.</summary>
  /// <param name="kind">The kind of connector.</param>
  /// <param name="from">Where it begins.</param>
  /// <param name="to">Where it ends.</param>
  /// <param name="start">Which way it leaves the shape it begins at, if it begins at one.</param>
  /// <param name="end">Which way the shape it ends at is left.</param>
  private static List<(double X, double Y)> _Route(string? kind, (double X, double Y) from, (double X, double Y) to, (int X, int Y)? start, (int X, int Y)? end) {
    const double stub = 500;
    (double X, double Y) Out((double X, double Y) point, (int X, int Y)? way) => way is { } of ? (point.X + of.X * stub, point.Y + of.Y * stub) : point;
    var (first, last) = (Out(from, start), Out(to, end));
    if (kind == "line")
      return [from, to];
    if (kind == "lines")
      return [from, first, last, to];

    // An end that is free leaves towards the other one, along the longer way.
    (int X, int Y) Towards(double x, double y) => Math.Abs(x) >= Math.Abs(y) ? (x < 0 ? -1 : 1, 0) : (0, y < 0 ? -1 : 1);
    var (a, b) = (start ?? Towards(to.X - from.X, to.Y - from.Y), end ?? Towards(from.X - to.X, from.Y - to.Y));
    (first, last) = (Out(from, a), Out(to, b));
    if (a.X != 0 != (b.X != 0)) {
      var corner = a.X != 0 ? (to.X, from.Y) : (from.X, to.Y);
      var isFree = (corner.Item1 - from.X) * a.X + (corner.Item2 - from.Y) * a.Y >= 0 && (corner.Item1 - to.X) * b.X + (corner.Item2 - to.Y) * b.Y >= 0;
      return isFree ? [from, corner, to] : [from, first, a.X != 0 ? (first.X, last.Y) : (last.X, first.Y), last, to];
    }

    var (middleX, middleY) = ((from.X + to.X) / 2, (from.Y + to.Y) / 2);
    if (a.X != 0) {
      if (a.X == b.X)
        middleX = a.X > 0 ? Math.Max(first.X, last.X) : Math.Min(first.X, last.X);
      else if ((to.X - from.X) * a.X < 0)
        return [from, first, (first.X, middleY), (last.X, middleY), last, to];
      return [from, (middleX, from.Y), (middleX, to.Y), to];
    }

    if (a.Y == b.Y)
      middleY = a.Y > 0 ? Math.Max(first.Y, last.Y) : Math.Min(first.Y, last.Y);
    else if ((to.Y - from.Y) * a.Y < 0)
      return [from, first, (middleX, first.Y), (middleX, last.Y), last, to];
    return [from, (from.X, middleY), (to.X, middleY), to];
  }

  /// <summary>The same style without an area.</summary>
  private static OdgStyle _Open(OdgStyle style) {
    var none = new OdgStyle();
    none.Graphic["draw:fill"] = "none";
    return none.Over(style);
  }

  private void _Caption(OdgNode shape, OdgStyle style, double width, double height, Matrix2D place, OdgPainter painter) {
    var tip = (X: OdgUnits.Length(shape["draw:caption-point-x"], 0), Y: OdgUnits.Length(shape["draw:caption-point-y"], 0));

    // The line leaves the box in the middle of the side that faces the point.
    var gap = OdgUnits.Length(style.Graphic.GetValueOrDefault("draw:caption-gap"), 0);
    var (away, down) = (tip.X < 0 ? tip.X : Math.Max(0, tip.X - width), tip.Y < 0 ? tip.Y : Math.Max(0, tip.Y - height));
    var from = Math.Abs(away) >= Math.Abs(down)
      ? (X: away < 0 ? -gap : width + gap, Y: height / 2)
      : (X: width / 2, Y: down < 0 ? -gap : height + gap);
    var tail = new EmfPath();
    tail.AddPolygon(style.Graphic.GetValueOrDefault("draw:caption-type") != "straight-line"
      ? Math.Abs(away) >= Math.Abs(down) ? [tip, ((tip.X + from.X) / 2, from.Y), from] : [tip, (from.X, (tip.Y + from.Y) / 2), from]
      : [tip, from], false);

    var box = new EmfPath();
    var corner = OdgUnits.Length(shape["draw:corner-radius"], 0);
    _Rectangle(box, width, height, corner, corner);
    this._Outline(box, true, style, place, painter);
    this._Outline(tail, false, style, place, painter);
    this._Text(shape, style, (0, 0, width, height), place, painter);
  }

  private void _CustomShape(OdgNode shape, OdgStyle style, double width, double height, Matrix2D place, OdgPainter painter) {
    if (shape.Child("draw:enhanced-geometry") is not { } geometry) {
      this._Text(shape, style, (0, 0, width, height), place, painter);
      return;
    }

    if (geometry["draw:extrusion"] == "true")
      this._notDrawn.Add("the depth of extruded shapes");

    var graphic = style.Graphic;
    var isLettering = geometry["draw:text-path"] == "true";
    var outline = new OdgCustomShape(geometry, width, height, graphic.GetValueOrDefault("draw:fill") != "none", graphic.GetValueOrDefault("draw:stroke") != "none");
    var turned = Matrix2D.Identity;
    if (outline.IsMirroredAcross)
      turned = turned.Then(new(-1, 0, 0, 1, width, 0));
    if (outline.IsMirroredDown)
      turned = turned.Then(new(1, 0, 0, -1, 0, height));

    // Turned over once, a shape turns and slants the other way round about its middle. The programs that write
    // these files mirror a shape that already lies as it should.
    if (outline.IsMirroredAcross != outline.IsMirroredDown) {
      var (middle, _) = place.Apply(width / 2, height / 2);
      place = new Matrix2D(-1, 0, 0, 1, width, 0).Then(place).Then(new(-1, 0, 0, 1, 2 * middle, 0));
    }

    if (!isLettering)
      foreach (var figure in outline.Figures()) {
        var inPage = turned.Then(place);
        if (figure.IsFilled && this._PaintOf(graphic, figure.Path, inPage, painter, figure.Shade) is { } paint)
          painter.Fill(figure.Path.AllClosed(), inPage, FillRule.EvenOdd, paint);
        if (figure.IsStroked && this._LineOf(graphic, painter) is { } line)
          painter.Stroke(figure.Path, inPage, line);
      }

    var (left, top, right, bottom) = isLettering ? (0, 0, width, height) : outline.TextArea;
    if (outline.IsMirroredAcross)
      (left, right) = (width - right, width - left);
    if (outline.IsMirroredDown)
      (top, bottom) = (height - bottom, height - top);

    // Text is never mirrored; in a shape turned upside down it stands on its head.
    var angle = -(OdgUnits.Angle(geometry["draw:text-rotate-angle"], Math.PI / 180) ?? 0) + (outline.IsMirroredDown ? Math.PI : 0);
    if (angle != 0) {
      var (x, y) = ((left + right) / 2, (top + bottom) / 2);

      // On its side the text has the area's height for its width.
      if (Math.Abs(Math.Sin(angle)) > 0.7072)
        (left, top, right, bottom) = (x - (bottom - top) / 2, y - (right - left) / 2, x + (bottom - top) / 2, y + (right - left) / 2);
      place = Matrix2D.Translation(-x, -y).Then(Matrix2D.Rotation(angle)).Then(Matrix2D.Translation(x, y)).Then(place);
    }

    if (isLettering) {
      // Letters bent along a path are drawn straight, as large as the shape.
      if (shape.AllText().Trim() != "")
        this._notDrawn.Add("the bends of lettering");
      this._Lettering(shape, style, width, height, place, painter);
    } else
      this._Text(shape, style, (left, top, right, bottom), place, painter, false, graphic.GetValueOrDefault("fo:wrap-option") == "wrap");
  }

  private void _Frame(OdgNode frame, OdgStyle style, double width, double height, Matrix2D place, OdgPainter painter) {
    var parts = frame.Name == "draw:frame" ? frame.Children : [frame];
    if (parts.FirstOrDefault(part => part.Name == "draw:text-box") is { } box) {
      (var top, height) = this._Grown(box, style, width, height, OdgUnits.Length(box["fo:min-height"] ?? frame["fo:min-height"], 0));
      place = Matrix2D.Translation(0, top).Then(place);
      var path = new EmfPath();
      var corner = OdgUnits.Length(box["draw:corner-radius"] ?? frame["draw:corner-radius"], 0);
      _Rectangle(path, width, height, corner, corner);
      this._Outline(path, true, style, place, painter);
      this._Text(box, style, (0, 0, width, height), place, painter, true);
      return;
    }

    if (parts.FirstOrDefault(part => part.Name == "table:table") is { } table) {
      this._Table(table, width, height, place, painter);
      return;
    }

    if (parts.Any(part => part.Name is "draw:plugin" or "draw:applet" or "draw:floating-frame"))
      this._notDrawn.Add("embedded programs");

    // Of several pictures the first that can be read counts; the others are there for programs that cannot read it.
    foreach (var part in parts)
      if (part.Name is "draw:image" or "draw:object" or "draw:object-ole" && this._PictureOf(part) is { } picture) {
        this._Picture(picture, style, width, height, place, painter);
        this._Text(part, style, (0, 0, width, height), place, painter);
        return;
      }

    this._isMissing = true;
    if (parts.Any(part => part.Name is "draw:object" or "draw:object-ole"))
      this._notDrawn.Add("embedded objects without a picture");
    else if (parts.Any(part => part.Name == "draw:image"))
      this._notDrawn.Add("pictures of a kind that is not read, or that are not in the file");
  }

  private RawImage? _PictureOf(OdgNode element) {
    var name = element["xlink:href"] ?? "";
    if (name != "" && element.Child("office:binary-data") == null && this._pictures.TryGetValue(name, out var known))
      return known;

    var picture = this._document.DataOf(element) is { } data ? OdgPicture.Read(data) : null;
    if (name != "")
      this._pictures[name] = picture;
    return picture;
  }

  private void _Picture(RawImage picture, OdgStyle style, double width, double height, Matrix2D place, OdgPainter painter) {
    var graphic = style.Graphic;
    var (ownWidth, ownHeight) = OdgPicture.SizeOf(picture);
    (width, height) = (width > 0 ? width : ownWidth, height > 0 ? height : ownHeight);
    var box = new EmfPath();
    box.AddRectangle(0, 0, width, height);
    if (this._PaintOf(graphic, box, place, painter, null, true) is { } ground)
      painter.Fill(box, place, FillRule.NonZero, ground);

    var part = (X: 0.0, Y: 0.0, Width: (double)picture.Width, Height: (double)picture.Height);
    if (graphic.GetValueOrDefault("fo:clip") is { } clip && clip.IndexOf('(') is >= 0 and var open && clip.IndexOf(')', open) is > 0 and var close) {
      // What is cut off is given from the top clockwise, in lengths of the uncut picture.
      var cuts = clip[(open + 1)..close].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
      if (cuts.Length == 4) {
        var (perX, perY) = (picture.Width / ownWidth, picture.Height / ownHeight);
        var (top, right, bottom, left) = (Cut(0) * perY, Cut(1) * perX, Cut(2) * perY, Cut(3) * perX);
        if (left + right < picture.Width && top + bottom < picture.Height)
          part = (left, top, picture.Width - left - right, picture.Height - top - bottom);

        double Cut(int index) => OdgUnits.Length(cuts[index], 0);
      }
    }

    if (graphic.GetValueOrDefault("style:mirror") is { } mirror && mirror.Contains("horizontal", StringComparison.Ordinal))
      place = new Matrix2D(-1, 0, 0, 1, width, 0).Then(place);

    var opacity = OdgUnits.Percent(graphic.GetValueOrDefault("draw:image-opacity")) ?? 1 - OdgUnits.Percent(graphic.GetValueOrDefault("draw:transparency"), 0);
    painter.Picture(OdgPicture.Adjusted(picture, style), width, height, part, place, opacity);
    if (this._LineOf(graphic, painter, true) is { } line)
      painter.Stroke(box, place, line);
  }

  /// <summary>What an area is filled with, or null for nothing.</summary>
  /// <param name="properties">The properties that say so.</param>
  /// <param name="path">The area, which patterns are laid out in.</param>
  /// <param name="place">Brings the area onto the page.</param>
  /// <param name="painter">What the area is drawn with.</param>
  /// <param name="shade">Changes every colour, or null.</param>
  /// <param name="hasNone">Whether an area that says nothing has no filling.</param>
  private VectorPaint? _PaintOf(IReadOnlyDictionary<string, string> properties, EmfPath path, Matrix2D place, OdgPainter painter, Func<Rgba32, Rgba32>? shade, bool hasNone = false) {
    shade ??= colour => colour;
    var kind = properties.GetValueOrDefault("draw:fill") ?? (hasNone ? "none" : "solid");
    if (kind == "none")
      return null;

    var box = path.Flatten(place.Then(painter.Page)).Bounds is { } bounds ? (bounds.MinX, bounds.MinY, bounds.MaxX - bounds.MinX, bounds.MaxY - bounds.MinY) : default;
    var solid = shade(OdgUnits.Colour(properties.GetValueOrDefault("draw:fill-color")) ?? _DefaultFill);
    var steps = (int)Math.Clamp(OdgUnits.Number(properties.GetValueOrDefault("draw:gradient-step-count")) ?? 0, 0, 256);
    var opacity = OdgUnits.Percent(properties.GetValueOrDefault("draw:opacity")) ?? 1 - OdgUnits.Percent(properties.GetValueOrDefault("draw:transparency"), 0);
    VectorPaint paint;
    switch (kind) {
      case "gradient" when this._styles.Find("draw:gradient", properties.GetValueOrDefault("draw:fill-gradient-name")) is { } gradient:
        paint = OdgGradientPaint.Of(gradient, this._document.BareAngle, box, steps).With(shade);
        break;
      case "hatch" when this._styles.Find("draw:hatch", properties.GetValueOrDefault("draw:fill-hatch-name")) is { } hatch:
        paint = new OdgHatchPaint(hatch, box, painter.Scale, properties.GetValueOrDefault("draw:fill-hatch-solid") == "true" ? solid : default, shade);
        break;
      case "bitmap" when this._styles.Find("draw:fill-image", properties.GetValueOrDefault("draw:fill-image-name")) is { } image:
        if (this._PictureOf(image) is not { } picture) {
          this._notDrawn.Add("pictures of a kind that is not read, or that are not in the file");
          return null;
        }

        paint = _Tiles(properties, image, picture, box, painter);
        break;
      case "gradient" or "hatch" or "bitmap":
        // Without its definition the area has nothing to show.
        return kind == "gradient" ? VectorPaint.Solid(solid.WithOpacity(opacity)) : null;
      default:
        paint = VectorPaint.Solid(solid);
        break;
    }

    var veilName = properties.GetValueOrDefault("draw:opacity-name") ?? properties.GetValueOrDefault("draw:transparency-name");
    if ((this._styles.Find("draw:opacity", veilName) ?? this._styles.Find("draw:transparency", veilName)) is { } veil) {
      var share = OdgGradientPaint.Of(veil, this._document.BareAngle, box, steps);

      // StarOffice says how much shines through and not how much is seen.
      return new OdgVeiledPaint(paint, veil.Name == "draw:opacity" ? share : share.With(colour => colour with { A = (byte)(255 - colour.A) }));
    }

    if (opacity >= 1)
      return paint;
    return kind == "solid" ? VectorPaint.Solid(solid.WithOpacity(opacity)) : new OdgVeiledPaint(paint, VectorPaint.Solid(Rgba32.Black.WithOpacity(opacity)));
  }

  /// <summary>Lays a picture out in an area.</summary>
  private static VectorPaint _Tiles(IReadOnlyDictionary<string, string> properties, OdgNode image, RawImage picture, (double X, double Y, double Width, double Height) box, OdgPainter painter) {
    var repeat = properties.GetValueOrDefault("style:repeat") ?? "repeat";
    var tile = box;
    var (shiftAcross, shiftDown) = (0.0, 0.0);
    if (repeat != "stretch") {
      var (ownWidth, ownHeight) = OdgPicture.SizeOf(picture);
      tile.Width = Size("width", OdgUnits.Length(image["svg:width"], ownWidth), box.Width);
      tile.Height = Size("height", OdgUnits.Length(image["svg:height"], ownHeight), box.Height);
      var point = properties.GetValueOrDefault("draw:fill-image-ref-point") ?? "center";
      tile.X += point.Contains("left", StringComparison.Ordinal) ? 0 : (box.Width - tile.Width) * (point.Contains("right", StringComparison.Ordinal) ? 1 : 0.5);
      tile.Y += point.Contains("top", StringComparison.Ordinal) ? 0 : (box.Height - tile.Height) * (point.Contains("bottom", StringComparison.Ordinal) ? 1 : 0.5);
      if (repeat == "repeat") {
        tile.X += tile.Width * OdgUnits.Percent(properties.GetValueOrDefault("draw:fill-image-ref-point-x"), 0);
        tile.Y += tile.Height * OdgUnits.Percent(properties.GetValueOrDefault("draw:fill-image-ref-point-y"), 0);
        var offset = (properties.GetValueOrDefault("draw:tile-repeat-offset") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var share = offset.Length > 0 ? Math.Clamp(OdgUnits.Percent(offset[0], 0), 0, 1) : 0;
        if (offset is [_, "vertical", ..])
          shiftDown = share;
        else
          shiftAcross = share;
      }
    }

    // A tile next to nothing in size would never fill the area.
    (tile.Width, tile.Height) = (Math.Max(tile.Width, 1e-3), Math.Max(tile.Height, 1e-3));
    var toImage = Matrix2D.Translation(-tile.X, -tile.Y).Then(Matrix2D.Scaling(picture.Width / tile.Width, picture.Height / tile.Height));
    var paint = new EmfImagePaint(OdgPicture.Adjusted(picture, OdgStyle.Empty), toImage, repeat == "repeat" && shiftAcross == 0 && shiftDown == 0 ? EmfWrapMode.Tile : EmfWrapMode.Clamp);
    return repeat == "stretch" ? paint : new OdgTilePaint(paint, tile, repeat == "repeat", shiftAcross, shiftDown);

    double Size(string side, double own, double whole) {
      var value = properties.GetValueOrDefault("draw:fill-image-" + side);
      return OdgUnits.Percent(value) is > 0 and var share ? share * whole : OdgUnits.Length(value) is > 0 and var length ? length * painter.Scale : own * painter.Scale;
    }
  }

  /// <summary>The smallest piece of a broken line.</summary>
  private const double _SmallestDash = 26.95;

  /// <summary>How an edge is drawn, or null for not at all.</summary>
  private OdgLineStyle? _LineOf(IReadOnlyDictionary<string, string> properties, OdgPainter painter, bool hasNone = false) {
    var kind = properties.GetValueOrDefault("draw:stroke") ?? (hasNone ? "none" : "solid");
    if (kind == "none")
      return null;

    var width = Math.Max(0, OdgUnits.Length(properties.GetValueOrDefault("svg:stroke-width"), 0));
    var opacity = OdgUnits.Percent(properties.GetValueOrDefault("svg:stroke-opacity")) ?? OdgUnits.Number(properties.GetValueOrDefault("svg:stroke-opacity")) ?? 1;
    var cap = properties.GetValueOrDefault("svg:stroke-linecap") switch { "round" => EmfLineCap.Round, "square" => EmfLineCap.Square, _ => EmfLineCap.Flat };

    // A line without a width is as thin as a pixel, and its dashes count from there.
    var drawn = width > 0 ? width : 1 / painter.Scale;
    var pen = new EmfPen {
      Width = drawn,
      StartCap = cap,
      EndCap = cap,
      DashCap = cap,
      Join = properties.GetValueOrDefault("draw:stroke-linejoin") switch { "miter" => EmfLineJoin.Miter, "middle" => EmfLineJoin.Miter, "bevel" or "none" => EmfLineJoin.Bevel, _ => EmfLineJoin.Round },
      MiterLimit = 1 / Math.Sin(7.5 * Math.PI / 180),
      Dashes = kind == "dash" && this._styles.Find("draw:stroke-dash", properties.GetValueOrDefault("draw:stroke-dash")) is { } dash ? Array.ConvertAll(_Dashes(dash, width), length => length / drawn) : []
    };
    return new(pen, (OdgUnits.Colour(properties.GetValueOrDefault("svg:stroke-color")) ?? new Rgba32(0x34, 0x65, 0xA4, 255)).WithOpacity(opacity)) {
      Start = this._MarkerOf(properties, "start", width),
      End = this._MarkerOf(properties, "end", width)
    };
  }

  private static double[] _Dashes(OdgNode dash, double width) {
    if (width == 0)
      width = _SmallestDash;

    var isRelative = dash.Attributes.Values.Any(value => value.EndsWith('%'));
    var gap = Of(dash["draw:distance"]);
    var pieces = new List<double>();
    foreach (var number in (ReadOnlySpan<int>)[1, 2]) {
      var count = (int)Math.Clamp(OdgUnits.Number(dash[$"draw:dots{number}"]) ?? 0, 0, 100);
      var length = Of(dash[$"draw:dots{number}-length"]);
      for (var i = 0; i < count; ++i) {
        pieces.Add(length);
        pieces.Add(gap);
      }
    }

    return [.. pieces];

    double Of(string? value) {
      var length = isRelative ? OdgUnits.Percent(value, 0) * width : OdgUnits.Length(value, 0);
      return length <= 0 ? width : isRelative ? length : Math.Max(length, _SmallestDash);
    }
  }

  private OdgMarker? _MarkerOf(IReadOnlyDictionary<string, string> properties, string end, double lineWidth) {
    if (this._styles.Find("draw:marker", properties.GetValueOrDefault($"draw:marker-{end}")) is not { } marker)
      return null;

    // A shape at the end is never narrower than its line, and a width in percent is one of the line's.
    var value = properties.GetValueOrDefault($"draw:marker-{end}-width");
    var width = OdgUnits.Percent(value) is { } share ? share * lineWidth : OdgUnits.Length(value, 300);
    var shape = new VectorPath();
    foreach (var (xs, ys, _) in OdgPaths.FromData(marker["svg:d"], Matrix2D.Identity, this._document.StaysAfterClosing).Flatten(Matrix2D.Identity).SubPaths)
      shape.AddPolygon(xs.Span, ys.Span);
    return new(shape, width, properties.GetValueOrDefault($"draw:marker-{end}-center") == "true");
  }
}
