using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>A gradient of one of the six styles, laid into a box.</summary>
/// <remarks>
/// Every style comes to a number between nought, which has the first colour, and one, which has the
/// last. Converted from LibreOffice's <c>basegfx/source/tools/gradienttools.cxx</c>; see the notice
/// beside this file.
/// </remarks>
internal sealed class OdgGradientPaint : VectorPaint {

  private readonly string _style;
  private readonly Matrix2D _toUnit;
  private readonly double _aspect;
  private readonly int _steps;
  private readonly GradientStop[] _stops;

  private OdgGradientPaint(string style, Matrix2D toUnit, double aspect, int steps, GradientStop[] stops)
    => (this._style, this._toUnit, this._aspect, this._steps, this._stops) = (style, toUnit, aspect, steps, stops);

  /// <summary>Lays the gradient of a definition into a box on the surface.</summary>
  /// <param name="definition">A <c>draw:gradient</c> or <c>draw:opacity</c>.</param>
  /// <param name="bareAngle">What an angle without a unit counts.</param>
  /// <param name="box">The box that is filled.</param>
  /// <param name="steps">How many bands of one colour there are to be; nought for as many as can be told apart.</param>
  public static OdgGradientPaint Of(OdgNode definition, double bareAngle, (double X, double Y, double Width, double Height) box, int steps) {
    var style = definition["draw:style"] ?? "linear";
    var border = Math.Clamp(OdgUnits.Percent(definition["draw:border"], 0), 0, 1);
    var angle = style == "radial" ? 0 : -(OdgUnits.Angle(definition["draw:angle"], bareAngle) ?? 0);
    var (x, y, width, height) = box;
    var isOneWay = style is not ("radial" or "ellipsoid" or "square" or "rectangular");
    switch (style) {
      case "radial":
        width = height = Math.Sqrt(width * width + height * height);
        break;
      case "ellipsoid":
        (width, height) = (width * Math.Sqrt(2), height * Math.Sqrt(2));
        break;
      case "square":
        width = height = Math.Max(width, height);
        break;
    }

    if (style != "ellipsoid" && angle != 0) {
      var (sin, cos) = Math.SinCos(angle);
      (width, height) = (width * Math.Abs(cos) + height * Math.Abs(sin), height * Math.Abs(cos) + width * Math.Abs(sin));
    }

    // From the unit square, or the square from -1 to 1 about the centre, to the box about its own centre.
    var rest = 1 - border;
    var unit = isOneWay
      ? style == "axial" ? new Matrix2D(1, 0, 0, rest / 2, -0.5, 0) : new Matrix2D(1, 0, 0, rest, -0.5, border - 0.5)
      : new Matrix2D(rest / 2, 0, 0, rest / 2, 0, 0);
    var centreX = isOneWay ? 0.5 : OdgUnits.Percent(definition["draw:cx"], 0.5);
    var centreY = isOneWay ? 0.5 : OdgUnits.Percent(definition["draw:cy"], 0.5);
    var place = unit.Then(Matrix2D.Scaling(width, height)).Then(Matrix2D.Rotation(angle)).Then(Matrix2D.Translation(x + box.Width * centreX, y + box.Height * centreY));

    // Without room for a ramp everything has the colour that lies outside of it.
    var toUnit = place.Inverse ?? new Matrix2D(0, 0, 0, 0, 1, style == "axial" ? 1 : 0);
    return new(style, toUnit, height > 0 ? width / height : 1, steps, _Stops(definition));
  }

  private static GradientStop[] _Stops(OdgNode definition) {
    var stops = new List<GradientStop>();
    var isOpacity = definition.Name == "draw:opacity";
    foreach (var child in definition.Children)
      if (child.Name is "loext:gradient-stop" or "loext:opacity-stop" or "draw:gradient-stop" or "draw:opacity-stop" && (OdgUnits.Number(child["svg:offset"]) ?? OdgUnits.Percent(child["svg:offset"])) is { } offset)
        stops.Add(new(Math.Clamp(offset, 0, 1), isOpacity
          ? Rgba32.Black.WithOpacity(OdgUnits.Percent(child["svg:stop-opacity"]) ?? OdgUnits.Number(child["svg:stop-opacity"]) ?? 1)
          : OdgUnits.Colour(child["loext:color-value"] ?? child["svg:stop-color"]) ?? Rgba32.Black));

    if (stops.Count >= 2)
      return [.. stops.OrderBy(stop => stop.Offset)];

    return isOpacity
      ? [new(0, Rgba32.Black.WithOpacity(OdgUnits.Percent(definition["draw:start"], 1))), new(1, Rgba32.Black.WithOpacity(OdgUnits.Percent(definition["draw:end"], 1)))]
      : [new(0, Colour("start")), new(1, Colour("end"))];

    Rgba32 Colour(string end) => EmfColours.Mix(Rgba32.Black, OdgUnits.Colour(definition[$"draw:{end}-color"]) ?? Rgba32.Black, OdgUnits.Percent(definition[$"draw:{end}-intensity"], 1));
  }

  /// <summary>How far inside an ellipse a point lies, where the ellipses within lose as much of their width as of their height.</summary>
  /// <param name="far">The point along the longer axis, whose end is one.</param>
  /// <param name="near">The point along the shorter axis.</param>
  /// <param name="aspect">How much longer the longer axis is.</param>
  private static double _Inwards(double far, double near, double aspect) {
    var (low, high) = (0.0, 1.0);
    for (var i = 0; i < 12; ++i) {
      var middle = (low + high) / 2;
      var (across, down) = (far * aspect / (aspect - middle), near / (1 - middle));
      if (across * across + down * down <= 1)
        low = middle;
      else
        high = middle;
    }

    return low;
  }

  /// <summary>The same gradient with other colours.</summary>
  public OdgGradientPaint With(Func<Rgba32, Rgba32> change)
    => new(this._style, this._toUnit, this._aspect, this._steps, Array.ConvertAll(this._stops, stop => stop with { Colour = change(stop.Colour) }));

  public override Rgba32 At(double x, double y) {
    var (u, v) = this._toUnit.Apply(x, y);
    (u, var across) = (Math.Abs(u), Math.Abs(v));
    var position = this._style switch {
      "axial" => Math.Min(1, across),
      "radial" => 1 - Math.Sqrt(u * u + across * across),
      "ellipsoid" when this._aspect > 1 => _Inwards(u, across, this._aspect),
      "ellipsoid" => _Inwards(across, u, 1 / this._aspect),
      "square" => 1 - Math.Max(u, across),
      "rectangular" when u >= 1 || across >= 1 => 0,
      "rectangular" when this._aspect > 1 => 1 - Math.Max((u - 1) * this._aspect + 1, across),
      "rectangular" => 1 - Math.Max(u, (across - 1) / this._aspect + 1),
      _ => v
    };
    position = Math.Clamp(position, 0, 1);
    if (this._steps > 1)
      position = Math.Min(this._steps - 1, Math.Floor(position * this._steps)) / (this._steps - 1);

    for (var i = 1; i < this._stops.Length; ++i)
      if (position < this._stops[i].Offset) {
        var (from, to) = (this._stops[i - 1], this._stops[i]);
        return EmfColours.Mix(from.Colour, to.Colour, (position - from.Offset) / (to.Offset - from.Offset));
      }

    return this._stops[^1].Colour;
  }
}

/// <summary>A paint that lets through as much as another says.</summary>
internal sealed class OdgVeiledPaint(VectorPaint paint, VectorPaint veil) : VectorPaint {
  public override Rgba32 At(double x, double y) => paint.At(x, y).WithOpacity(veil.At(x, y).A / 255.0);
}

/// <summary>Straight lines at a distance from one another, thin as a pixel, over a colour or nothing.</summary>
internal sealed class OdgHatchPaint : VectorPaint {

  private readonly Rgba32 _line, _ground;
  private readonly (double X, double Y, double Offset)[] _families;
  private readonly double _distance;

  /// <param name="definition">A <c>draw:hatch</c>.</param>
  /// <param name="box">The box that is filled, on the surface.</param>
  /// <param name="scale">How many pixels a hundredth of a millimetre has.</param>
  /// <param name="ground">The colour between the lines.</param>
  /// <param name="shade">Changes the colour of the lines.</param>
  public OdgHatchPaint(OdgNode definition, (double X, double Y, double Width, double Height) box, double scale, Rgba32 ground, Func<Rgba32, Rgba32> shade) {
    (this._line, this._ground) = (shade(OdgUnits.Colour(definition["draw:color"]) ?? Rgba32.Black), ground);

    // Lines closer than three pixels would run together, so they are kept that far apart.
    this._distance = Math.Max(3, OdgUnits.Length(definition["draw:distance"], 0) * scale);
    var angle = OdgUnits.Angle(definition["draw:rotation"], Math.PI / 1800) ?? 0;
    ReadOnlySpan<double> angles = definition["draw:style"] switch {
      "triple" => [angle, angle - Math.PI / 2, angle - Math.PI / 4],
      "double" => [angle, angle - Math.PI / 2],
      _ => [angle]
    };
    this._families = new (double, double, double)[angles.Length];
    for (var i = 0; i < angles.Length; ++i) {
      // Across the lines; the first one lies one distance from the corner the lines set out from.
      var (sin, cos) = Math.SinCos(-angles[i]);
      var reach = (box.Height * Math.Abs(cos) + box.Width * Math.Abs(sin)) / 2;
      this._families[i] = (-sin, cos, reach - (box.X + box.Width / 2) * -sin - (box.Y + box.Height / 2) * cos);
    }
  }

  public override Rgba32 At(double x, double y) {
    var cover = 0.0;
    foreach (var (nx, ny, offset) in this._families) {
      var along = (x * nx + y * ny + offset) / this._distance;
      cover = Math.Max(cover, 1 - Math.Abs(along - Math.Round(along)) * this._distance);
    }

    if (cover <= 0)
      return this._ground;
    return this._ground.A == 0 ? this._line.WithOpacity(cover) : EmfColours.Mix(this._ground, this._line, cover);
  }
}

/// <summary>A picture laid out in tiles, or once.</summary>
/// <param name="picture">Paints the picture where the first tile lies.</param>
/// <param name="tile">The first tile, on the surface.</param>
/// <param name="repeats">Whether more tiles follow on all sides.</param>
/// <param name="shiftAcross">How far each other row is shifted, as a share of a tile.</param>
/// <param name="shiftDown">How far each other column is shifted, as a share of a tile.</param>
internal sealed class OdgTilePaint(VectorPaint picture, (double X, double Y, double Width, double Height) tile, bool repeats, double shiftAcross, double shiftDown) : VectorPaint {
  public override Rgba32 At(double x, double y) {
    var (u, v) = ((x - tile.X) / tile.Width, (y - tile.Y) / tile.Height);
    if (!repeats)
      return u is >= 0 and < 1 && v is >= 0 and < 1 ? picture.At(x, y) : default;

    if (((long)Math.Floor(v) & 1) != 0)
      u -= shiftAcross;
    if (((long)Math.Floor(u) & 1) != 0)
      v -= shiftDown;
    return picture.At(tile.X + (u - Math.Floor(u)) * tile.Width, tile.Y + (v - Math.Floor(v)) * tile.Height);
  }
}
