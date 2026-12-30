using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>The parts of a page that consist of text: labels, text boxes, tables and measures.</summary>
internal sealed partial class OdgRenderer {

  private IReadOnlyList<OdgParagraph> _Paragraphs(OdgNode element, OdgStyle style) => new OdgTextReader(this._document, this._styles, this._faces, this._fields).Read(element, style);

  private static bool _HasText(IReadOnlyList<OdgParagraph> paragraphs) => paragraphs.Any(paragraph => paragraph.Runs.Count > 0 || paragraph.Label != null);

  /// <summary>How far text keeps away from the sides of its shape.</summary>
  private static (double Left, double Top, double Right, double Bottom) _PaddingOf(IReadOnlyDictionary<string, string> properties, double across, double down) {
    var all = properties.GetValueOrDefault("fo:padding");
    return (Of("left", across), Of("top", down), Of("right", across), Of("bottom", down));

    double Of(string side, double otherwise) => OdgUnits.Length(properties.GetValueOrDefault("fo:padding-" + side) ?? all, otherwise);
  }

  private static bool _RunsDown(OdgStyle style) => (style.Graphic.GetValueOrDefault("style:writing-mode") ?? style.Paragraph.GetValueOrDefault("style:writing-mode")) is "tb-rl" or "tb" or "tb-lr";

  private static bool _Fits(IReadOnlyDictionary<string, string> graphic) => graphic.GetValueOrDefault("draw:fit-to-size") == "shrink-to-fit" || graphic.GetValueOrDefault("style:shrink-to-fit") == "true";

  private static bool _IsStretched(IReadOnlyDictionary<string, string> graphic) => graphic.GetValueOrDefault("draw:fit-to-size") is "true" or "all" or "proportional" or "all-lines";

  /// <summary>How high a text box is once it has room for its text, and how far its top moves for that.</summary>
  private (double Top, double Height) _Grown(OdgNode box, OdgStyle style, double width, double height, double least) {
    var graphic = style.Graphic;
    height = Math.Max(height, least);

    // Only where the box itself is seen does it matter how high it is.
    if (graphic.GetValueOrDefault("draw:auto-grow-height") == "false" || _RunsDown(style) || _Fits(graphic) || _IsStretched(graphic) || graphic.GetValueOrDefault("draw:auto-grow-width") == "true"
      || graphic.GetValueOrDefault("draw:fill") is null or "none" && graphic.GetValueOrDefault("draw:stroke") is null or "none" && height > 0)
      return (0, height);

    var paragraphs = this._Paragraphs(box, style);
    if (!_HasText(paragraphs))
      return (0, height);

    var (left, top, right, bottom) = _PaddingOf(graphic, 0, 0);
    var room = Math.Max(1, width - left - right);
    var more = new OdgTextLayout(paragraphs, room, room).Height + top + bottom - height;

    // A few tenths of a millimetre come from faces that are not quite those the box was fitted to.
    if (more <= 100)
      return (0, height);
    return (graphic.GetValueOrDefault("draw:textarea-vertical-align") switch { "middle" => -more / 2, "bottom" => -more, _ => 0 }, height + more);
  }

  /// <summary>Draws the text of a shape.</summary>
  /// <param name="shape">The element the paragraphs stand in.</param>
  /// <param name="style">The shape's style.</param>
  /// <param name="area">The room for the text with its padding.</param>
  /// <param name="place">Brings the area onto the page.</param>
  /// <param name="painter">What the text is drawn with.</param>
  /// <param name="isBox">Whether the shape is there for its text, which then always keeps within its sides.</param>
  /// <param name="wraps">Whether lines of another shape are broken at its sides.</param>
  private void _Text(OdgNode shape, OdgStyle style, (double Left, double Top, double Right, double Bottom) area, Matrix2D place, OdgPainter painter, bool isBox = false, bool wraps = false) {
    var paragraphs = this._Paragraphs(shape, style);
    if (!_HasText(paragraphs))
      return;

    var graphic = style.Graphic;
    if (graphic.GetValueOrDefault("draw:fit-to-contour") == "true")
      this._notDrawn.Add("the shape of text that follows an outline");
    if (graphic.GetValueOrDefault("draw:fontwork-style") is not (null or "none"))
      this._notDrawn.Add("the bends of lettering");

    var (left, top, right, bottom) = _PaddingOf(graphic, 0, 0);
    (left, top, right, bottom) = (area.Left + left, area.Top + top, area.Right - right, area.Bottom - bottom);

    // Where the padding leaves no room the text has a place without a size, in the middle of what is left.
    if (right < left)
      left = right = (left + right) / 2;
    if (bottom < top)
      top = bottom = (top + bottom) / 2;

    var wasOnDark = painter.IsOnDark;
    if (graphic.GetValueOrDefault("draw:fill") != "none" && OdgUnits.Percent(graphic.GetValueOrDefault("draw:opacity"), 1) > 0.5)
      painter.IsOnDark = _IsDark(graphic);

    var across = graphic.GetValueOrDefault("draw:textarea-horizontal-align") ?? "justify";
    var down = graphic.GetValueOrDefault("draw:textarea-vertical-align") ?? "top";
    if (_RunsDown(style)) {
      // The lines run down the page and follow one another from right to left.
      place = Matrix2D.Rotation(Math.PI / 2).Then(Matrix2D.Translation(right, top)).Then(place);
      this._Laid(paragraphs, style, bottom - top, right - left, down == "justify" ? "justify" : down switch { "middle" => "center", "bottom" => "right", _ => "left" }, across switch { "center" => "middle", "left" => "bottom", _ => "top" }, place, painter, isBox, wraps, true);
    } else
      this._Laid(paragraphs, style, right - left, bottom - top, across, down, Matrix2D.Translation(left, top).Then(place), painter, isBox, wraps, false);

    painter.IsOnDark = wasOnDark;
  }

  private void _Laid(IReadOnlyList<OdgParagraph> paragraphs, OdgStyle style, double width, double height, string across, string down, Matrix2D place, OdgPainter painter, bool isBox, bool wraps, bool runsDown) {
    var graphic = style.Graphic;
    if (_IsStretched(graphic)) {
      this._Stretched(paragraphs, width, height, place, painter);
      return;
    }

    if (style.Columns is { } columns && (int)Math.Clamp(OdgUnits.Number(columns["fo:column-count"]) ?? 1, 1, 100) is > 1 and var count) {
      _InColumns(paragraphs, count, OdgUnits.Length(columns["fo:column-gap"], 0), width, height, down, place, painter, runsDown);
      return;
    }

    // Text that need not keep within the shape is as wide as it is by itself, and stands where its shape says.
    wraps = (isBox || wraps) && graphic.GetValueOrDefault("draw:auto-grow-width") != "true";
    var most = wraps ? width : OdgTextLayout.Unlimited;
    var least = across == "justify" ? width : 0;
    var layout = _Fits(graphic) ? _Shrunk(paragraphs, least, most, height) : new OdgTextLayout(paragraphs, least, most);
    if (across == "justify" && !isBox && layout.Width > width)
      across = style.Paragraph.GetValueOrDefault("fo:text-align") switch { "center" => "center", "end" or "right" => "right", _ => "left" };

    var x = across switch { "center" => (width - layout.Width) / 2, "right" => width - layout.Width, _ => 0 };
    var y = down switch { "middle" => (height - layout.Height) / 2, "bottom" => height - layout.Height, _ => 0 };
    painter.Text(layout, Matrix2D.Translation(x, y).Then(place), runsDown);
  }

  /// <summary>Makes text smaller until it fits.</summary>
  private static OdgTextLayout _Shrunk(IReadOnlyList<OdgParagraph> paragraphs, double least, double most, double height) {
    var layout = new OdgTextLayout(paragraphs, least, most);
    if (layout.Height <= height || height <= 0)
      return layout;

    // The distances of lines give way first, down to four fifths.
    const double spacing = 0.8;
    double low = 0.05, high = 1;
    for (var i = 0; i < 10; ++i) {
      var middle = (low + high) / 2;
      if (new OdgTextLayout(paragraphs, least, most, middle, spacing).Height <= height)
        low = middle;
      else
        high = middle;
    }

    return new(paragraphs, least, most, low, spacing);
  }

  private void _Stretched(IReadOnlyList<OdgParagraph> paragraphs, double width, double height, Matrix2D place, OdgPainter painter) {
    var layout = new OdgTextLayout(paragraphs, 0, OdgTextLayout.Unlimited);
    if (layout.Width > 0 && layout.Height > 0)
      painter.Text(layout, Matrix2D.Scaling(width / layout.Width, height / layout.Height).Then(place));
  }

  /// <summary>Draws lettering that a shape bends, without its bends: the letters fill the shape's box in the shape's colours.</summary>
  private void _Lettering(OdgNode shape, OdgStyle style, double width, double height, Matrix2D place, OdgPainter painter) {
    var paragraphs = this._Paragraphs(shape, style);
    if (!_HasText(paragraphs))
      return;

    var layout = new OdgTextLayout(paragraphs, 0, OdgTextLayout.Unlimited);
    var letters = new EmfPath();
    foreach (var line in layout.Lines)
      foreach (var piece in line.Pieces) {
        var x = piece.X;
        for (var i = 0; i < piece.Codes.Length; ++i) {
          if (piece.Codes[i] > ' ')
            piece.Style.Face.Draw(letters, piece.Codes[i], Matrix2D.Scaling(piece.Style.DrawnSize, piece.Style.DrawnSize).Then(Matrix2D.Translation(x, line.Baseline)));
          x += piece.Advances[i];
        }
      }

    if (_BoundsOf(letters) is not { } box || box.Right <= box.Left || box.Bottom <= box.Top)
      return;

    place = Matrix2D.Translation(-box.Left, -box.Top).Then(Matrix2D.Scaling(width / (box.Right - box.Left), height / (box.Bottom - box.Top))).Then(place);
    if (this._PaintOf(style.Graphic, letters, place, painter, null) is { } paint)
      painter.Fill(letters, place, FillRule.NonZero, paint);
    if (this._LineOf(style.Graphic, painter) is { } edge)
      painter.Stroke(letters, place, edge);
  }

  private static void _InColumns(IReadOnlyList<OdgParagraph> paragraphs, int count, double gap, double width, double height, string down, Matrix2D place, OdgPainter painter, bool runsDown) {
    var room = Math.Max(1, (width - gap * (count - 1)) / count);
    var layout = new OdgTextLayout(paragraphs, room, room);
    var column = 0;
    var start = 0.0;
    var highest = 0.0;
    var parts = new List<(int Column, double Start, OdgLine Line)>();
    foreach (var line in layout.Lines) {
      if (line.Bottom - start > height + 1 && column < count - 1 && line.Top > start) {
        ++column;
        start = line.Top;
      }

      highest = Math.Max(highest, line.Bottom - start);
      parts.Add((column, start, line));
    }

    var y = down switch { "middle" => (height - highest) / 2, "bottom" => height - highest, _ => 0 };
    foreach (var part in parts.GroupBy(part => (part.Column, part.Start)))
      painter.Text(layout.Of([.. part.Select(of => of.Line)]), Matrix2D.Translation(part.Key.Column * (room + gap), y - part.Key.Start).Then(place), runsDown);
  }

  /// <summary>A dimension line: the line itself, its two guides and its text.</summary>
  /// <remarks>Converted from LibreOffice's <c>sdrmeasureprimitive2d.cxx</c>; see the notice beside this file.</remarks>
  private void _Measure(OdgNode shape, OdgStyle style, Matrix2D place, OdgPainter painter) {
    var graphic = style.Graphic;
    var (x1, y1, x2, y2) = (OdgUnits.Length(shape["svg:x1"], 0), OdgUnits.Length(shape["svg:y1"], 0), OdgUnits.Length(shape["svg:x2"], 0), OdgUnits.Length(shape["svg:y2"], 0));
    var length = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
    var angle = Math.Atan2(y2 - y1, x2 - x1);
    var along = Matrix2D.Rotation(angle).Then(Matrix2D.Translation(x1, y1)).Then(place);

    // Text across the line is turned by a quarter, and none stands on its head.
    var isAcross = graphic.GetValueOrDefault("draw:parallel") == "true";
    var turned = isAcross ? angle - Math.PI / 2 : angle;
    if (isAcross && turned < -Math.PI)
      turned += 2 * Math.PI;
    var isUpsideDown = turned > Math.PI / 4 || turned < -Math.PI * 3 / 4;

    // What the document wrote into the fields is only what they showed last.
    var (value, unit) = _Length(length, graphic);
    var paragraphs = this._Paragraphs(shape.With("text:measure", field => field["text:kind"] switch { "value" => value, "unit" => unit, "gap" => unit == "" ? "" : " ", _ => null }), style);
    if (!_HasText(paragraphs) && graphic.GetValueOrDefault("draw:show-unit") != null)
      paragraphs = this._Paragraphs(OdgNode.OfParagraph(unit == "" ? value : $"{value} {unit}"), style);
    var layout = new OdgTextLayout(paragraphs, 0, OdgTextLayout.Unlimited);
    var hasText = _HasText(paragraphs);
    var (textWidth, textHeight) = !hasText ? (0, 0) : isAcross ? (layout.Height, layout.Width) : (layout.Width, layout.Height);

    var line = this._LineOf(graphic, painter);
    var (startWidth, startLength) = Marked(line?.Start);
    var (endWidth, endLength) = Marked(line?.End);
    var needed = startLength + endLength + (startWidth + endWidth) / 2;
    var outside = (startLength + endLength + startWidth + endWidth) / 2;
    var half = line == null ? 0 : OdgUnits.Length(graphic.GetValueOrDefault("svg:stroke-width"), 0) / 2;
    var arrowsOutside = needed > length;
    var isBelow = graphic.GetValueOrDefault("draw:placing") == "below";
    var side = graphic.GetValueOrDefault("draw:measure-align") switch { "left-outside" => -1, "right-outside" => 1, "inside" => 0, _ => 2 };
    var height = graphic.GetValueOrDefault("draw:measure-vertical-align") switch { "below" => 1, "center" => 0, _ => -1 };
    var isSplit = height == 0;
    if (side == 2) {
      side = textWidth > length ? -1 : 0;
      arrowsOutside |= textWidth + (isSplit ? needed : startLength + endLength + (startWidth + endWidth) / 8) > length;
    }

    arrowsOutside |= side != 0;
    if (isBelow || isUpsideDown && !isAcross)
      height = -height;

    var distance = OdgUnits.Length(graphic.GetValueOrDefault("draw:line-distance"), 800);
    var y = isBelow ? distance : -distance;
    if (line != null) {
      if (arrowsOutside) {
        Part((-(isSplit || side != -1 ? outside : startLength + textWidth), y), (0, y), false, true);
        Part((length, y), (length + (isSplit || side != 1 ? outside : endLength + textWidth), y), true, false);
        if (!isSplit || side != 0)
          Part((0, y), (length, y), false, false);
      } else if (isSplit) {
        var piece = (length - (textWidth + (startLength + endLength) / 4)) / 2;
        Part((0, y), (piece, y), true, false);
        Part((length - piece, y), (length, y), false, true);
      } else
        Part((0, y), (length, y), true, true);

      var overhang = OdgUnits.Length(graphic.GetValueOrDefault("draw:guide-overhang"), 200) + distance;
      var gap = OdgUnits.Length(graphic.GetValueOrDefault("draw:guide-distance"), 100);
      var sign = isBelow ? 1 : -1;
      Part((0, sign * (gap - OdgUnits.Length(graphic.GetValueOrDefault("draw:start-guide"), 0))), (0, sign * overhang), false, false);
      Part((length, sign * (gap - OdgUnits.Length(graphic.GetValueOrDefault("draw:end-guide"), 0))), (length, sign * overhang), false, false);
    }

    if (!hasText)
      return;

    var padding = _PaddingOf(graphic, 0, 0);
    var textX = side switch {
      -1 => -(startLength + textWidth + outside * 0.18 + half) - (isSplit ? outside - startLength : 0) - padding.Right,
      1 => length + endLength + outside * 0.18 + half + (isSplit ? outside - endLength : 0) + padding.Left,
      _ => (length - textWidth) / 2 + (padding.Left - padding.Right) / 2
    };
    var textY = height switch {
      -1 => y - (textHeight + outside * 0.1 + half) - padding.Bottom,
      1 => y + outside * 0.1 + half + padding.Top,
      _ => y - textHeight / 2 + (padding.Top - padding.Bottom) / 2
    };
    var turn = Matrix2D.Translation(-layout.Width / 2, -layout.Height / 2).Then(Matrix2D.Rotation((isAcross ? -Math.PI / 2 : 0) + (isUpsideDown ? Math.PI : 0)));
    painter.Text(layout, turn.Then(Matrix2D.Translation(textX + textWidth / 2, textY + textHeight / 2)).Then(along));
    return;

    static (double Width, double Length) Marked(OdgMarker? marker) => marker == null ? (0, 0) : (marker.Width, marker.Length * (marker.IsCentred ? 0.5 : 1));

    void Part((double X, double Y) from, (double X, double Y) to, bool hasStart, bool hasEnd) {
      var path = new EmfPath();
      path.AddPolygon([from, to], false);
      painter.Stroke(path, along, line with { Start = hasStart ? line.Start : null, End = hasEnd ? line.End : null });
    }
  }

  /// <summary>Writes the length a dimension line measures.</summary>
  private static (string Value, string Unit) _Length(double length, IReadOnlyDictionary<string, string> graphic) {
    var unit = graphic.GetValueOrDefault("draw:unit") is { } given and not "automatic" ? given : "cm";
    var value = length / unit switch { "mm" => 100, "m" => 100_000, "km" => 1e8, "pt" => OdgUnits.PerPoint, "pc" => OdgUnits.PerPoint * 12, "inch" or "in" => OdgUnits.PerInch, "ft" => OdgUnits.PerInch * 12, "mi" => OdgUnits.PerInch * 63360, _ => 1000 };
    var places = (int)Math.Clamp(OdgUnits.Number(graphic.GetValueOrDefault("draw:decimal-places")) ?? 2, 0, 9);
    return (value.ToString("0." + new string('#', places), CultureInfo.InvariantCulture), graphic.GetValueOrDefault("draw:show-unit") == "true" ? unit : "");
  }
}
