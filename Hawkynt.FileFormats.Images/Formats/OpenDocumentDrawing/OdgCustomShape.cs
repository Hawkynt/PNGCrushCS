using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>One figure of a custom shape and how it is painted.</summary>
/// <param name="Path">Its outline, in hundredths of a millimetre from the shape's corner.</param>
/// <param name="IsFilled">Whether its area is painted.</param>
/// <param name="IsStroked">Whether its line is drawn.</param>
/// <param name="Brightness">How much white, or below nought black, is mixed into the area's colour.</param>
internal sealed record OdgFigure(EmfPath Path, bool IsFilled = true, bool IsStroked = true, double Brightness = 0) {

  /// <summary>How much lighter or darker the area is than the shape's colour, for the shapes StarOffice brought along.</summary>
  public double Luminance { get; init; }

  /// <summary>The colour the figure's area has where the shape has the given one.</summary>
  public Rgba32 Shade(Rgba32 colour) {
    if (this.Luminance == 0)
      return this.Brightness == 0 ? colour : EmfColours.Mix(colour, this.Brightness > 0 ? new(255, 255, 255, colour.A) : new(0, 0, 0, colour.A), Math.Abs(this.Brightness));

    // Lighter means more value and less saturation, darker only less value.
    var share = Math.Abs(this.Luminance);
    if (this.Luminance < 0)
      return EmfColours.Mix(colour, new(0, 0, 0, colour.A), share);

    double top = Math.Max(colour.R, Math.Max(colour.G, colour.B)), bottom = Math.Min(colour.R, Math.Min(colour.G, colour.B));
    var value = share * 255 + (1 - share) * top;
    var saturation = top == 0 ? 0 : (top - bottom) / top * (1 - share);
    return new(Channel(colour.R), Channel(colour.G), Channel(colour.B), colour.A);

    byte Channel(byte channel) => (byte)Math.Round(value * (1 - saturation * (top == bottom ? 0 : (top - channel) / (top - bottom))));
  }
}

/// <summary>Builds the outline of <c>draw:enhanced-geometry</c> from its path and its formulas.</summary>
/// <remarks>
/// Converted from LibreOffice's <c>EnhancedCustomShape2d</c> and <c>EnhancedCustomShapeFormulas</c>;
/// see the notice beside this file.
/// </remarks>
internal sealed class OdgCustomShape {

  /// <summary>The number of values each command of a path takes at a time; nought stands for none.</summary>
  private static int _OperandsOf(char command) => command switch {
    'M' or 'L' or 'X' or 'Y' => 2,
    'Q' or 'G' => 4,
    'C' or 'T' or 'U' => 6,
    'A' or 'B' or 'W' or 'V' => 8,
    _ => 0
  };

  /// <summary>The most steps of a path that are drawn.</summary>
  private const int _MaximumSteps = 200_000;

  private readonly OdgFormulas _formulas;
  private readonly OdgNode _geometry;
  private readonly double _left, _top, _boxWidth, _boxHeight, _width, _height, _ratioX = 1, _ratioY = 1;
  private readonly string _type;

  /// <summary>Whether the shape is turned over from side to side, or from top to bottom.</summary>
  public bool IsMirroredAcross { get; }

  public bool IsMirroredDown { get; }

  public OdgCustomShape(OdgNode geometry, double width, double height, bool isFilled, bool isStroked) {
    (this._geometry, this._width, this._height, this._type) = (geometry, width, height, geometry["draw:type"] ?? "");
    this.IsMirroredAcross = geometry["draw:mirror-horizontal"] == "true";
    this.IsMirroredDown = geometry["draw:mirror-vertical"] == "true";

    var box = OdgUnits.Numbers(geometry["svg:viewBox"]);
    (this._left, this._top, this._boxWidth, this._boxHeight) = box.Length >= 4 ? (box[0], box[1], Math.Abs(box[2]), Math.Abs(box[3])) : (0, 0, 21600, 21600);

    // A stretch point lets the longer side of the shape grow beyond the box instead of stretching it.
    if (geometry["draw:path-stretchpoint-x"] != null && height > 0)
      this._ratioX = Math.Max(1, width / height);
    if (geometry["draw:path-stretchpoint-y"] != null && width > 0)
      this._ratioY = Math.Max(1, height / width);

    var equations = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var child in geometry.Children)
      if (child.Name == "draw:equation")
        equations.TryAdd(child["draw:name"] ?? "", child["draw:formula"] ?? "");

    this._formulas = new(equations, OdgUnits.Numbers(geometry["draw:modifiers"]), new Dictionary<string, double>(StringComparer.Ordinal) {
      ["pi"] = Math.PI,
      ["left"] = this._left,
      ["top"] = this._top,
      ["right"] = (this._left + this._boxWidth) * this._ratioX,
      ["bottom"] = (this._top + this._boxHeight) * this._ratioY,
      ["xstretch"] = OdgUnits.Number(geometry["draw:path-stretchpoint-x"]) ?? 0,
      ["ystretch"] = OdgUnits.Number(geometry["draw:path-stretchpoint-y"]) ?? 0,
      ["hasstroke"] = isStroked ? 1 : 0,
      ["hasfill"] = isFilled ? 1 : 0,
      ["width"] = this._boxWidth,
      ["height"] = this._boxHeight,
      ["logwidth"] = width,
      ["logheight"] = height
    });
  }

  private double _ScaleX => this._boxWidth > 0 ? this._width / this._boxWidth / this._ratioX : this._IsOffice ? 1 : 0;
  private double _ScaleY => this._boxHeight > 0 ? this._height / this._boxHeight / this._ratioY : this._IsOffice ? 1 : 0;
  private bool _IsOffice => this._type.StartsWith("ooxml-", StringComparison.Ordinal);

  /// <summary>Where the shape's text goes, before the shape is mirrored.</summary>
  public (double Left, double Top, double Right, double Bottom) TextArea {
    get {
      var values = _Tokens(this._geometry["draw:text-areas"]).Take(4).ToArray();
      if (values.Length < 4)
        return (0, 0, this._width, this._height);

      var ((left, top), (right, bottom)) = (this._Point(values, 0), this._Point(values, 2));
      (left, right, top, bottom) = (Math.Min(left, right), Math.Max(left, right), Math.Min(top, bottom), Math.Max(top, bottom));
      return right - left <= 1 || bottom - top <= 1 ? (0, 0, this._width, this._height) : (left, top, right, bottom);
    }
  }

  /// <summary>Parts a path into its commands, its numbers and the names of its formulas.</summary>
  private static List<string> _Tokens(string? path) {
    var tokens = new List<string>();
    var text = path ?? "";
    for (var at = 0; at < text.Length;) {
      var start = at;
      var first = text[at++];
      if (char.IsWhiteSpace(first) || first == ',')
        continue;

      if (first is '?' or '$')
        while (at < text.Length && char.IsAsciiLetterOrDigit(text[at]))
          ++at;
      else if (char.IsAsciiDigit(first) || first is '-' or '+' or '.')
        while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] is '.' or 'e' || text[at] is '-' or '+' && text[at - 1] == 'e'))
          ++at;
      else if (char.IsAsciiLetterLower(first))
        while (at < text.Length && char.IsAsciiLetterLower(text[at]))
          ++at;

      tokens.Add(text[start..at]);
    }

    return tokens;
  }

  private (double X, double Y) _Point(IReadOnlyList<string> tokens, int at) => (this._Across(tokens[at]), this._Down(tokens[at + 1]));

  // A coordinate that names the far side of the box itself moves out with it.
  private double _Across(string token) {
    var value = this._formulas.Value(token);
    return ((char.IsAsciiDigit(token[0]) && value == this._boxWidth ? value * this._ratioX : value) - this._left) * this._ScaleX;
  }

  private double _Down(string token) {
    var value = this._formulas.Value(token);
    return ((char.IsAsciiDigit(token[0]) && value == this._boxHeight ? value * this._ratioY : value) - this._top) * this._ScaleY;
  }

  /// <summary>
  /// How the areas of the shapes StarOffice brought along differ in colour: the first digit says how
  /// many differ, each further one by how many tenths, from -8 to 7. The last one goes for all that follow.
  /// </summary>
  private uint _Shading => this._type switch {
    "can" => 0x20400000,
    "cube" => 0x302E0000,
    "mso-spt189" or "quad-bevel" or "col-502ad400" => 0x502CE400,
    "mso-spt190" => 0x702CE4CE,
    "mso-spt192" => 0x702CE4C5,
    "mso-spt198" => 0x702CE4EC,
    "mso-spt191" or "mso-spt193" or "mso-spt194" or "mso-spt195" or "mso-spt196" or "mso-spt197" or "mso-spt199" or "mso-spt200" => 0x602CE4C0,
    "paper" or "smiley" => 0x20E00000,
    "col-60da8460" => 0x60ECC240,
    "mso-spt102" or "mso-spt103" or "mso-spt104" or "mso-spt105" => 0x20D00000,
    "mso-spt53" or "mso-spt54" or "mso-spt107" or "mso-spt108" or "vertical-scroll" or "horizontal-scroll" => 0x30EE0000,
    _ when this._type.StartsWith("col-", StringComparison.Ordinal) && uint.TryParse(this._type.AsSpan(4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var shading) => shading,
    _ => 0
  };

  /// <summary>The figures of the shape, from the lowest to the topmost.</summary>
  public IReadOnlyList<OdgFigure> Figures() {
    var figures = this._Figures();
    var shading = this._Shading;
    var count = (int)(shading >> 28);
    if (this._IsOffice || this._type is "" or "non-primitive")
      return figures;

    var index = 0;
    return figures.ConvertAll(figure => {
      if (!figure.IsFilled)
        return figure;

      var tenths = count == 0 ? 0 : (int)(shading << ((1 + Math.Min(index++, count - 1)) * 4)) >> 28;
      return figure with { Brightness = 0, Luminance = tenths / 10.0 };
    });
  }

  private List<OdgFigure> _Figures() {
    var figures = new List<OdgFigure>();
    var tokens = _Tokens(this._geometry["draw:enhanced-path"]);
    var figure = new Builder();
    var (command, steps) = (' ', 0);
    for (var at = 0; at < tokens.Count;) {
      if (char.IsAsciiLetterUpper(tokens[at][0])) {
        command = tokens[at++][0];
        switch (command) {
          case 'Z':
            figure.Close();
            continue;
          case 'N':
            figure.AddTo(figures);
            figure = new();
            continue;
          case 'F':
            figure.IsFilled = false;
            continue;
          case 'S':
            figure.IsStroked = false;
            continue;
          case 'H':
            figure.Brightness = -0.4;
            continue;
          case 'I':
            figure.Brightness = -0.2;
            continue;
          case 'J':
            figure.Brightness = 0.4;
            continue;
          case 'K':
            figure.Brightness = 0.2;
            continue;
        }
      }

      var count = _OperandsOf(command);
      if (count == 0 || at + count > tokens.Count || tokens.Skip(at).Take(count).Any(token => char.IsAsciiLetterUpper(token[0]))) {
        // Something this path has no use for; the next command goes on from here.
        ++at;
        continue;
      }

      if (++steps > _MaximumSteps)
        break;

      var operands = tokens.GetRange(at, count);
      at += count;
      this._Step(figure, command, operands);
      // The quarters of ellipses take turns in how they set out, and further points of a move are lines.
      command = command switch { 'X' => 'Y', 'Y' => 'X', 'M' => 'L', _ => command };
    }

    figure.AddTo(figures);
    return figures;
  }

  private void _Step(Builder figure, char command, IReadOnlyList<string> tokens) {
    switch (command) {
      case 'M':
        figure.Begin();
        figure.Add(this._Point(tokens, 0));
        break;
      case 'L':
        figure.Add(this._Point(tokens, 0));
        break;
      case 'C':
        figure.Curve(this._Point(tokens, 0), this._Point(tokens, 2), this._Point(tokens, 4));
        break;
      case 'Q': {
        var ((x, y), (toX, toY)) = (this._Point(tokens, 0), this._Point(tokens, 2));
        if (figure.Last is not var (fromX, fromY)) {
          figure.Add((toX, toY));
          break;
        }

        figure.Curve(((fromX + 2 * x) / 3, (fromY + 2 * y) / 3), ((2 * x + toX) / 3, (2 * y + toY) / 3), (toX, toY));
        break;
      }
      case 'X' or 'Y':
        this._Quarter(figure, this._Point(tokens, 0), command == 'X');
        break;
      case 'T' or 'U':
        this._Ellipse(figure, command == 'U', tokens);
        break;
      case 'G':
        this._ArcOn(figure, tokens);
        break;
      default:
        this._BoxedArc(figure, command, tokens);
        break;
    }
  }

  /// <summary>A quarter of an ellipse from the last point to another, setting out along one axis.</summary>
  private void _Quarter(Builder figure, (double X, double Y) to, bool setsOutAcross) {
    const double handle = 0.5522847498307936;
    if (figure.Last is not var (x, y)) {
      figure.Add(to);
      return;
    }

    var (dx, dy) = (to.X - x, to.Y - y);
    figure.Curve(
      setsOutAcross ? (x + dx * handle, y) : (x, y + dy * handle),
      setsOutAcross ? (to.X, to.Y - dy * handle) : (to.X - dx * handle, to.Y),
      to
    );
  }

  /// <summary>Shapes whose ellipses are always whole ones, whatever their angles seem to say.</summary>
  private static readonly HashSet<string> _WholeEllipses = new(StringComparer.Ordinal) { "ellipse", "ring", "smiley", "sun", "forbidden", "flowchart-connector", "flowchart-summing-junction", "flowchart-or", "cloud-callout" };

  /// <summary>An ellipse, or a part of one, about a centre, between two angles.</summary>
  private void _Ellipse(Builder figure, bool begins, IReadOnlyList<string> tokens) {
    var centre = this._Point(tokens, 0);
    var (radiusX, radiusY) = (this._formulas.Value(tokens[2]), this._formulas.Value(tokens[3]));
    var (start, end) = (this._formulas.Value(tokens[4]), this._formulas.Value(tokens[5]));
    if (begins)
      figure.Begin();

    var (across, down) = (radiusX * this._ScaleX, radiusY * this._ScaleY);
    if (across == 0 && down == 0) {
      figure.Add(centre);
      return;
    }

    if (this._type.StartsWith("mso", StringComparison.Ordinal)) {
      // The binary files of Microsoft Office count against the clock and give a sweep in place of an end.
      var unit = this._type == "mso-spt143" ? Math.PI / 180 : Math.PI / 180 / 65536;
      figure.Arc(centre, across, down, -start * unit, -end * unit);
      return;
    }

    if (_WholeEllipses.Contains(this._type) || Math.Abs(Math.Abs(end - start) - 360) < 1e-9) {
      figure.Arc(centre, across, down, _OnCircle(start, radiusX, radiusY), 2 * Math.PI);
      return;
    }

    var from = _OnCircle(start, radiusX, radiusY);
    var sweep = (_OnCircle(end, radiusX, radiusY) - from) % (2 * Math.PI);
    figure.Arc(centre, across, down, from, sweep < 0 ? sweep + 2 * Math.PI : sweep);
  }

  /// <summary>Where on a circle lies what a ray at an angle in degrees meets on the ellipse made of it.</summary>
  private static double _OnCircle(double degrees, double radiusX, double radiusY) {
    var (sin, cos) = Math.SinCos(degrees % 360 * Math.PI / 180);
    return radiusX == 0 || radiusY == 0 ? degrees * Math.PI / 180 : Math.Atan2(sin / Math.Abs(radiusY), cos / Math.Abs(radiusX));
  }

  /// <summary>An arc that goes on from the last point, given by its radii, where it starts and how far it goes.</summary>
  private void _ArcOn(Builder figure, IReadOnlyList<string> tokens) {
    if (figure.Last is not var (x, y))
      return;

    var (radiusX, radiusY) = (this._formulas.Value(tokens[0]), this._formulas.Value(tokens[1]));
    var (start, swing) = (this._formulas.Value(tokens[2]), this._formulas.Value(tokens[3]));
    if (this._IsOffice)
      swing = Math.Clamp(swing, -360, 360);
    if (radiusX == 0 && radiusY == 0 || swing == 0)
      return;

    var from = _OnCircle(start, radiusX, radiusY);
    var sweep = _OnCircle(start + swing, radiusX, radiusY) - from;

    // As many whole turns as the swing has, and the rest in its direction.
    sweep %= 2 * Math.PI;
    if (swing > 0 && sweep <= 1e-12)
      sweep += 2 * Math.PI;
    else if (swing < 0 && sweep >= -1e-12)
      sweep -= 2 * Math.PI;
    if (Math.Abs(swing) >= 360)
      sweep = Math.Sign(swing) * 2 * Math.PI;

    var (across, down) = (radiusX * this._ScaleX, radiusY * this._ScaleY);
    var (sin, cos) = Math.SinCos(from);
    figure.Arc((x - across * cos, y - down * sin), across, down, from, sweep);
  }

  /// <summary>An arc of the ellipse in a box, from the ray through one point to that through another.</summary>
  private void _BoxedArc(Builder figure, char command, IReadOnlyList<string> tokens) {
    var ((x1, y1), (x2, y2), first, second) = (this._Point(tokens, 0), this._Point(tokens, 2), this._Point(tokens, 4), this._Point(tokens, 6));
    if (command is 'B' or 'V')
      figure.Begin();

    var (centre, across, down) = (((x1 + x2) / 2, (y1 + y2) / 2), Math.Abs(x2 - x1) / 2, Math.Abs(y2 - y1) / 2);
    if (across == 0 || down == 0)
      return;

    var (from, to) = (AngleOf(first), AngleOf(second));
    var sweep = (to - from) % (2 * Math.PI);
    if (command is 'W' or 'V')
      sweep = sweep <= 0 ? sweep + 2 * Math.PI : sweep;
    else
      sweep = sweep >= 0 ? sweep - 2 * Math.PI : sweep;
    figure.Arc(centre, across, down, from, sweep);
    return;

    double AngleOf((double X, double Y) point) => Math.Atan2((point.Y - centre.Item2) / down, (point.X - centre.Item1) / across);
  }

  /// <summary>Gathers the pieces of one figure.</summary>
  private sealed class Builder {

    private readonly EmfPath _path = new();
    private bool _begins = true;
    private bool _allClosed = true;
    private int _pieces;
    private (double X, double Y) _first;

    public bool IsFilled = true, IsStroked = true;
    public double Brightness;

    /// <summary>Where the last step ended, or null at the beginning of a piece.</summary>
    public (double X, double Y)? Last => this._begins ? null : this._path.Current;

    /// <summary>Ends the piece before; one that came back to where it began is closed.</summary>
    public void Begin() {
      if (this._pieces > 0) {
        if (this._pieces > 1 && this._path.Current == this._first)
          this._path.Close();
        else
          this._allClosed = false;
      }

      (this._begins, this._pieces) = (true, 0);
    }

    public void Close() {
      if (!this._begins)
        this._path.Close();
      (this._begins, this._pieces) = (true, 0);
    }

    public void Add((double X, double Y) point) {
      if (this._begins) {
        this._path.MoveTo(point);
        (this._begins, this._first) = (false, point);
        return;
      }

      this._path.LineTo(point);
      ++this._pieces;
    }

    public void Curve((double X, double Y) first, (double X, double Y) second, (double X, double Y) to) {
      if (this._begins)
        this.Add(first);
      this._path.CurveTo(first, second, to);
      ++this._pieces;
    }

    public void Arc((double X, double Y) centre, double radiusX, double radiusY, double start, double sweep) {
      var (sin, cos) = Math.SinCos(start);
      if (this._begins)
        this.Add((centre.X + radiusX * cos, centre.Y + radiusY * sin));
      this._path.AddArc(centre.X - radiusX, centre.Y - radiusY, 2 * radiusX, 2 * radiusY, start, Math.Clamp(sweep, -200, 200), false);
      ++this._pieces;
    }

    public void AddTo(List<OdgFigure> figures) {
      this.Begin();
      if (this._path.IsEmpty)
        return;

      // The area of a figure left open is painted all the same, but its line has no last side.
      if (this._allClosed || !this.IsFilled || !this.IsStroked) {
        figures.Add(new(this._path, this.IsFilled, this.IsStroked, this.Brightness));
        return;
      }

      figures.Add(new(this._path, true, false, this.Brightness));
      figures.Add(new(this._path, false, true, this.Brightness));
    }
  }
}
