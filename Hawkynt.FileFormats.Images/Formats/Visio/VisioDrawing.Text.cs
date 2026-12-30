using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core.Vector;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Visio;

/// <summary>The part that sets text.</summary>
internal sealed partial class VisioDrawing {

  /// <summary>The characters that look alike, without their paragraph's break.</summary>
  private readonly record struct Piece(string Text, int Row);

  private void _Text(VisioLook look, double width, double height, Matrix2D place, bool isMirrored, double? layerColour) {
    if (look.Text is not { Characters.Length: > 0 } text)
      return;

    var cells = look.Cells;
    var (boxWidth, boxHeight) = (cells.Number(VisioCell.TxtWidth, width), cells.Number(VisioCell.TxtHeight, height));
    var block = Matrix2D.Translation(-cells.Number(VisioCell.TxtLocPinX, boxWidth / 2), -cells.Number(VisioCell.TxtLocPinY, boxHeight / 2))
      .Then(Matrix2D.Rotation(cells.Number(VisioCell.TxtAngle, 0)))
      .Then(Matrix2D.Translation(cells.Number(VisioCell.TxtPinX, width / 2), cells.Number(VisioCell.TxtPinY, height / 2)))
      .Then(place);

    // Letters are turned with their shape, but never mirrored.
    var (x, y) = block.ApplyVector(1, 0);
    var angle = Math.Atan2(y, x) + (isMirrored ? Math.PI : 0);
    var middle = block.Apply(boxWidth / 2, boxHeight / 2);
    var (frameWidth, frameHeight) = (Math.Abs(boxWidth) * this._scale * _PerInch, Math.Abs(boxHeight) * this._scale * _PerInch);
    var turned = Math.Abs(Math.IEEERemainder(angle, 2 * Math.PI)) < 1e-6 ? Matrix2D.Identity : Matrix2D.Rotation(angle);
    var where = Matrix2D.Translation(-frameWidth / 2, -frameHeight / 2).Then(turned).Then(Matrix2D.Translation(middle.X, middle.Y));

    var paragraphs = this._Paragraphs(look, text, layerColour);
    if (paragraphs.Count == 0)
      return;

    var style = this._Style("graphic", OdgNode.OfProperties("style:graphic-properties", new Dictionary<string, string>(StringComparer.Ordinal) {
      ["draw:stroke"] = "none", ["draw:fill"] = "none", ["draw:auto-grow-height"] = "false", ["draw:auto-grow-width"] = "false",
      ["draw:textarea-vertical-align"] = cells.Integer(VisioCell.VerticalAlign, 1) switch { 0 => "top", 2 => "bottom", _ => "middle" },
      ["fo:padding-left"] = _Length(cells.Number(VisioCell.LeftMargin, 0)), ["fo:padding-right"] = _Length(cells.Number(VisioCell.RightMargin, 0)),
      ["fo:padding-top"] = _Length(cells.Number(VisioCell.TopMargin, 0)), ["fo:padding-bottom"] = _Length(cells.Number(VisioCell.BottomMargin, 0))
    }));
    this._Frame(where, frameWidth, frameHeight, style, OdgNode.Of("draw:text-box", [], [.. paragraphs]));
  }

  /// <summary>Goes along the characters and the runs that say how they look.</summary>
  private List<OdgNode> _Paragraphs(VisioLook look, VisioText text, double? layerColour) {
    var result = new List<OdgNode>();
    var characters = text.Characters.TrimEnd('\0');
    var (looks, layouts, tabs) = (new RunReader(look.CharacterRuns), new RunReader(look.ParagraphRuns), new RunReader(look.TabRuns));
    var spans = new Dictionary<int, (string Style, VisioCells Cells)>();
    var styles = new Dictionary<(int, int), (string Style, string? List)>();
    var pieces = new List<Piece>();
    var piece = new StringBuilder();
    var (field, row) = (0, looks.Row);
    var opening = (layouts.Row, tabs.Row);
    var isOpen = false;
    foreach (var character in characters) {
      if (!isOpen)
        (opening, isOpen) = ((layouts.Row, tabs.Row), true);
      if (looks.Row != row)
        EndPiece();
      row = looks.Row;

      if (character is '\n' or '\r' or '\u000E')
        EndParagraph();
      else if (character is VisioText.Field || text.IsBytes && character == VisioText.OldField) {
        EndPiece();
        if (field < look.Fields.Count && look.Fields[field] != "")
          pieces.Add(new(look.Fields[field], ~row));
        ++field;
      } else if (character is '\u2028' or '\v')
        piece.Append('\n');
      else if (character is '\t' or >= ' ')
        piece.Append(character);

      looks.Next();
      layouts.Next();
      tabs.Next();
    }

    if (isOpen)
      EndParagraph();
    return pieces.Count == 0 && result.TrueForAll(_IsEmpty) ? [] : result;

    void EndPiece() {
      if (piece.Length > 0)
        pieces.Add(new(piece.ToString(), row));
      piece.Clear();
    }

    void EndParagraph() {
      EndPiece();
      if (!styles.TryGetValue(opening, out var style))
        styles[opening] = style = this._ParagraphStyle(look, opening.Item1, opening.Item2);

      // An empty paragraph is as high as the characters it would have.
      if (pieces.Count == 0)
        pieces.Add(new("", row));
      var paragraph = OdgNode.Of("text:p", [("text:style-name", style.Style)], [.. pieces.Select(Span)]);
      result.Add(style.List is { } list ? OdgNode.Of("text:list", [("text:style-name", list)], OdgNode.Of("text:list-item", [], paragraph)) : paragraph);
      pieces.Clear();
      isOpen = false;
    }

    OdgNode Span(Piece piece) {
      // Fields are characters already; only the text itself may be bytes.
      var isField = piece.Row < 0;
      var number = isField ? ~piece.Row : piece.Row;
      if (!spans.TryGetValue(number, out var span)) {
        var cells = look.CharacterRow(number);
        spans[number] = span = (this._Style("text", OdgNode.OfProperties("style:text-properties", this._Characters(look, cells, layerColour))), cells);
      }

      var shown = text.IsBytes && !isField ? VisioCodePages.Decode(piece.Text, span.Cells.Integer(VisioCell.CodePage)) : piece.Text;
      return OdgNode.Of("text:span", [("text:style-name", span.Style)], [.. _Written(shown)]);
    }
  }

  private static bool _IsEmpty(OdgNode paragraph) => paragraph.AllText() == "";

  /// <summary>Characters as elements, of which white space needs its own.</summary>
  private static IEnumerable<OdgNode> _Written(string text) {
    var start = 0;
    for (var i = 0; i <= text.Length; ++i)
      if (i == text.Length || text[i] is ' ' or '\t' or '\n') {
        if (i > start)
          yield return new("", text[start..i]);
        if (i < text.Length)
          yield return OdgNode.Of(text[i] switch { ' ' => "text:s", '\t' => "text:tab", _ => "text:line-break" }, []);
        start = i + 1;
      }
  }

  private Dictionary<string, string> _Characters(VisioLook look, VisioCells cells, double? layerColour) {
    var (style, letters, position) = (cells.Integer(VisioCell.Style), cells.Integer(VisioCell.Case), cells.Integer(VisioCell.Pos));
    var properties = new Dictionary<string, string>(StringComparer.Ordinal) {
      ["fo:font-family"] = cells.Text(VisioCell.Font) is { Length: > 0 } font ? font : "Arial",
      ["fo:font-size"] = _Number(Math.Clamp(cells.Number(VisioCell.Size, 12.0 / 72) * 72, 0.1, 10000)) + "pt",
      ["fo:color"] = _Colour(layerColour ?? cells.Number(VisioCell.Color, 0)),
      ["loext:opacity"] = _Percent(1 - Math.Clamp(cells.Number(VisioCell.ColorTrans, 0), 0, 1)),
      ["fo:font-weight"] = (style & 1) != 0 ? "bold" : "normal",
      ["fo:font-style"] = (style & 2) != 0 ? "italic" : "normal"
    };
    if ((style & 4) != 0 || cells.IsSet(VisioCell.DblUnderline)) {
      properties["style:text-underline-style"] = "solid";
      properties["style:text-underline-type"] = cells.IsSet(VisioCell.DblUnderline) ? "double" : "single";
    }

    if (cells.IsSet(VisioCell.Strikethru) || cells.IsSet(VisioCell.DoubleStrikethrough)) {
      properties["style:text-line-through-style"] = "solid";
      properties["style:text-line-through-type"] = cells.IsSet(VisioCell.DoubleStrikethrough) ? "double" : "single";
    }

    if (cells.IsSet(VisioCell.Overline))
      properties["style:text-overline-style"] = "solid";
    if ((style & 8) != 0)
      properties["fo:font-variant"] = "small-caps";
    if (letters is 1 or 2)
      properties["fo:text-transform"] = letters == 1 ? "uppercase" : "capitalize";
    if (position is 1 or 2)
      properties["style:text-position"] = position == 1 ? "super" : "sub";
    if (cells.Number(VisioCell.FontScale, 1) is > 0 and not 1 and var scale)
      properties["style:text-scale"] = _Percent(Math.Min(scale, 10));
    if (look.Cells.Number(VisioCell.TextBkgnd) is >= 0 and var ground && look.Cells.Number(VisioCell.TextBkgndTrans, 0) < 1)
      properties["fo:background-color"] = _Colour(ground);
    return properties;
  }

  private (string Style, string? List) _ParagraphStyle(VisioLook look, int row, int tabs) {
    var cells = look.ParagraphRow(row);
    var line = cells.Number(VisioCell.SpLine, -1.2);
    var isRightToLeft = cells.IsSet(VisioCell.Flags);
    var properties = new Dictionary<string, string>(StringComparer.Ordinal) {
      ["fo:text-indent"] = _Length(cells.Number(VisioCell.IndFirst, 0)),
      ["fo:margin-left"] = _Length(cells.Number(VisioCell.IndLeft, 0)),
      ["fo:margin-right"] = _Length(cells.Number(VisioCell.IndRight, 0)),
      ["fo:margin-top"] = _Length(cells.Number(VisioCell.SpBefore, 0)),
      ["fo:margin-bottom"] = _Length(cells.Number(VisioCell.SpAfter, 0)),
      ["fo:line-height"] = line > 0 ? _Length(line) : _Percent(line < 0 ? -line : 1),
      ["fo:text-align"] = cells.Integer(VisioCell.HorzAlign, 1) switch { 0 => isRightToLeft ? "end" : "left", 2 => isRightToLeft ? "left" : "end", 3 or 4 => "justify", _ => "center" }
    };
    if (look.Cells.Number(VisioCell.DefaultTabStop, 0.5) is > 0 and var distance)
      properties["style:tab-stop-distance"] = _Length(distance);

    var stops = look.Tabs(tabs).Select(stop => OdgNode.Of("style:tab-stop", stop.Alignment is >= 0 and <= 2
      ? [("style:position", _Length(stop.Position)), ("style:type", stop.Alignment switch { 0 => "left", 1 => "center", _ => "right" })]
      : [("style:position", _Length(stop.Position)), ("style:type", "char"), ("style:char", ".")])).ToArray();
    var style = this._Style("paragraph", OdgNode.OfProperties("style:paragraph-properties", properties, stops.Length == 0 ? [] : [OdgNode.Of("style:tab-stops", [], stops)]));
    return (style, cells.Integer(VisioCell.Bullet) > 0 ? this._List(cells) : null);
  }

  private string _List(VisioCells cells) {
    var bullet = cells.Text(VisioCell.BulletStr) is { Length: > 0 } own && own[0] != '\uE000' ? own : cells.Integer(VisioCell.Bullet) switch {
      2 => "○", 3 => "■", 4 => "□", 5 => "❖", 6 => "➢", 7 => "✔", _ => "•"
    };
    var size = cells.Number(VisioCell.BulletFontSize, 0);
    var letters = new Dictionary<string, string>(StringComparer.Ordinal) { ["fo:font-size"] = size < 0 ? _Percent(-size) : "100%" };
    if (cells.Text(VisioCell.BulletFont) is { Length: > 0 } font)
      letters["fo:font-family"] = font;

    var name = "l" + this._styles.Count.ToString(CultureInfo.InvariantCulture);
    this._styles.Add(OdgNode.Of("text:list-style", [("style:name", name)],
      OdgNode.Of("text:list-level-style-bullet", [("text:level", "1"), ("text:bullet-char", bullet)],
        OdgNode.Of("style:list-level-properties", [("text:min-label-width", _Length(cells.Number(VisioCell.TextPosAfterBullet, 0) is > 0 and var room ? room : 0.25))]),
        OdgNode.OfProperties("style:text-properties", letters))));
    return name;
  }

  /// <summary>Tells which row counts for each character; the last one goes on where there is no further one.</summary>
  private struct RunReader(IReadOnlyList<VisioRun> runs) {
    private int _index, _used;

    public readonly int Row => this._index < runs.Count ? runs[this._index].Row : 0;

    public void Next() {
      ++this._used;
      while (this._index + 1 < runs.Count && this._used >= runs[this._index].Count) {
        ++this._index;
        this._used = 0;
      }
    }
  }
}
