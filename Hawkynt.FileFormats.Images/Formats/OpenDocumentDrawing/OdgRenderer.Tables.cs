using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Tables, whose cells are shapes of their own.</summary>
internal sealed partial class OdgRenderer {

  private const int _MaximumCells = 100_000;

  private sealed record _Cell(OdgNode Element, OdgStyle Style, int Row, int Column, int Rows, int Columns) {
    public required IReadOnlyList<OdgParagraph> Paragraphs { get; init; }
    public (double Left, double Top, double Right, double Bottom) Padding { get; init; }
  }

  private void _Table(OdgNode table, double width, double height, Matrix2D place, OdgPainter painter) {
    var columns = new List<(double Size, string? Cells)>();
    var rows = new List<(OdgNode Element, double Size, string? Cells)>();
    Gather(table);
    if (rows.Count == 0)
      return;

    var cells = this._Cells(table, columns, rows);
    var across = _Shares([.. columns.Select(column => column.Size)], width);
    var down = rows.Select(row => row.Size).ToArray();

    // A row is as high as the highest text that stands in it alone.
    foreach (var cell in cells.OrderBy(cell => cell.Rows)) {
      var room = Math.Max(1, across.Skip(cell.Column).Take(cell.Columns).Sum() - cell.Padding.Left - cell.Padding.Right);
      var needed = (_HasText(cell.Paragraphs) ? new OdgTextLayout(cell.Paragraphs, room, room).Height : 0) + cell.Padding.Top + cell.Padding.Bottom;
      var last = Math.Min(cell.Row + cell.Rows, down.Length) - 1;
      down[last] += Math.Max(0, needed - down.Skip(cell.Row).Take(cell.Rows).Sum());
    }

    var total = down.Sum();
    if (total < height && total > 0)
      down = Array.ConvertAll(down, size => size * height / total);

    var (xs, ys) = (_Edges(across), _Edges(down));
    foreach (var cell in cells) {
      var (left, top, right, bottom) = (xs[cell.Column], ys[cell.Row], xs[Math.Min(cell.Column + cell.Columns, xs.Length - 1)], ys[Math.Min(cell.Row + cell.Rows, ys.Length - 1)]);
      var area = new EmfPath();
      area.AddRectangle(left, top, right - left, bottom - top);
      if (this._PaintOf(cell.Style.Graphic, area, place, painter, null, true) is { } paint)
        painter.Fill(area, place, FillRule.NonZero, paint);
      else if (OdgUnits.Colour(cell.Style.Table.GetValueOrDefault("fo:background-color")) is { } colour)
        painter.Fill(area, place, FillRule.NonZero, VectorPaint.Solid(colour));
    }

    // Edges lie over the areas of all cells.
    foreach (var cell in cells) {
      var (left, top, right, bottom) = (xs[cell.Column], ys[cell.Row], xs[Math.Min(cell.Column + cell.Columns, xs.Length - 1)], ys[Math.Min(cell.Row + cell.Rows, ys.Length - 1)]);
      Edge(cell, "left", (left, top), (left, bottom));
      Edge(cell, "top", (left, top), (right, top));
      Edge(cell, "right", (right, top), (right, bottom));
      Edge(cell, "bottom", (left, bottom), (right, bottom));
      if (!_HasText(cell.Paragraphs))
        continue;

      var room = Math.Max(1, right - left - cell.Padding.Left - cell.Padding.Right);
      var layout = new OdgTextLayout(cell.Paragraphs, room, room);
      var free = bottom - top - cell.Padding.Top - cell.Padding.Bottom - layout.Height;
      var share = (cell.Style.Graphic.GetValueOrDefault("draw:textarea-vertical-align") ?? cell.Style.Table.GetValueOrDefault("style:vertical-align")) switch { "middle" => 0.5, "bottom" => 1, _ => 0 };
      var wasOnDark = painter.IsOnDark;
      painter.IsOnDark = cell.Style.Graphic.GetValueOrDefault("draw:fill") == "solid" ? _IsDark(cell.Style.Graphic) : wasOnDark;
      painter.Text(layout, Matrix2D.Translation(left + cell.Padding.Left, top + cell.Padding.Top + free * share).Then(place));
      painter.IsOnDark = wasOnDark;
    }

    return;

    void Gather(OdgNode container) {
      foreach (var child in container.Children) {
        var repeats = (int)Math.Clamp(OdgUnits.Number(child["table:number-columns-repeated"] ?? child["table:number-rows-repeated"]) ?? 1, 1, _MaximumCells);
        switch (child.Name) {
          case "table:table-column": {
            var size = OdgUnits.Length(this._styles.Resolve("table-column", child["table:style-name"]).Table.GetValueOrDefault("style:column-width"), 0);
            for (var i = 0; i < repeats && columns.Count < _MaximumCells; ++i)
              columns.Add((size, child["table:default-cell-style-name"]));
            break;
          }
          case "table:table-row": {
            var style = this._styles.Resolve("table-row", child["table:style-name"]).Table;
            for (var i = 0; i < repeats && rows.Count < _MaximumCells; ++i)
              rows.Add((child, OdgUnits.Length(style.GetValueOrDefault("style:row-height") ?? style.GetValueOrDefault("style:min-row-height"), 0), child["table:default-cell-style-name"]));
            break;
          }
          case "table:table-columns" or "table:table-header-columns" or "table:table-column-group" or "table:table-rows" or "table:table-header-rows" or "table:table-row-group":
            Gather(child);
            break;
        }
      }
    }

    void Edge(_Cell cell, string side, (double, double) from, (double, double) to) {
      // The kinds of properties a border is found in have changed over the years.
      foreach (var properties in (ReadOnlySpan<Dictionary<string, string>>)[cell.Style.Paragraph, cell.Style.Table, cell.Style.Graphic]) {
        if ((properties.GetValueOrDefault("fo:border-" + side) ?? properties.GetValueOrDefault("fo:border")) is not { } border)
          continue;

        double? thick = null;
        Rgba32? colour = null;
        var kind = "";
        foreach (var word in border.Split(' ', StringSplitOptions.RemoveEmptyEntries))
          if (OdgUnits.Length(word) is { } size)
            thick = size;
          else if (OdgUnits.Colour(word) is { } of)
            colour = of;
          else
            kind = word;

        if (thick is not > 0 || kind is "none" or "hidden")
          return;

        var line = new EmfPath();
        line.AddPolygon([from, to], false);
        var pen = new EmfPen { Width = thick.Value, StartCap = EmfLineCap.Square, EndCap = EmfLineCap.Square, Dashes = kind switch { "dotted" => [1, 1], "dashed" => [3, 1], _ => [] } };
        if (kind != "double")
          painter.Stroke(line, place, new(pen, colour ?? Rgba32.Black));
        else
          // Two lines with a gap between, each a third of the whole.
          foreach (var third in (ReadOnlySpan<double>)[-thick.Value / 3, thick.Value / 3])
            painter.Stroke(line, (from.Item1 == to.Item1 ? Matrix2D.Translation(third, 0) : Matrix2D.Translation(0, third)).Then(place), new(pen with { Width = thick.Value / 3 }, colour ?? Rgba32.Black));
        return;
      }
    }
  }

  private static double[] _Shares(double[] sizes, double whole) {
    var total = sizes.Sum();
    if (whole <= 0)
      return sizes;
    return total > 0 ? Array.ConvertAll(sizes, size => size * whole / total) : Array.ConvertAll(sizes, _ => whole / sizes.Length);
  }

  private static double[] _Edges(double[] sizes) {
    var edges = new double[sizes.Length + 1];
    for (var i = 0; i < sizes.Length; ++i)
      edges[i + 1] = edges[i] + sizes[i];
    return edges;
  }

  private List<_Cell> _Cells(OdgNode table, List<(double Size, string? Cells)> columns, List<(OdgNode Element, double Size, string? Cells)> rows) {
    var cells = new List<_Cell>();
    var template = this._styles.Find("table:table-template", table["table:template-name"]);
    var count = 0;
    for (var row = 0; row < rows.Count; ++row) {
      var column = 0;
      foreach (var element in rows[row].Element.Children) {
        if (element.Name is not ("table:table-cell" or "table:covered-table-cell"))
          continue;

        var repeats = (int)Math.Clamp(OdgUnits.Number(element["table:number-columns-repeated"]) ?? 1, 1, _MaximumCells);
        for (var i = 0; i < repeats; ++i, ++column) {
          if (++count > _MaximumCells)
            throw new System.IO.InvalidDataException($"A table has more than {_MaximumCells} cells.");

          while (columns.Count <= column)
            columns.Add((0, null));
          if (element.Name == "table:covered-table-cell")
            continue;

          var name = element["table:style-name"] ?? rows[row].Cells ?? columns[column].Cells;
          var style = this._styles.Resolve("table-cell", name);
          foreach (var part in _PartsOf(table, row, column, rows.Count, columns.Count))
            if (template?.Child("table:" + part)?["table:style-name"] is { } own)
              style = style.Over(this._styles.Resolve("table-cell", own));

          var padding = _PaddingOf(style.Graphic, 0, 0);
          if (style.Table.Keys.Any(key => key.StartsWith("fo:padding", StringComparison.Ordinal)))
            padding = _PaddingOf(style.Table, padding.Left, padding.Top);
          cells.Add(new(element, style, row, column, Span("table:number-rows-spanned"), Span("table:number-columns-spanned")) { Paragraphs = this._Paragraphs(element, style), Padding = padding });
        }

        int Span(string attribute) => (int)Math.Clamp(OdgUnits.Number(element[attribute]) ?? 1, 1, _MaximumCells);
      }
    }

    return cells;
  }

  /// <summary>The parts of a table's template that hold for a cell, those that count most first.</summary>
  private static IEnumerable<string> _PartsOf(OdgNode table, int row, int column, int rows, int columns) {
    var (first, last) = (Uses("first-row"), Uses("last-row"));
    if (first && row == 0)
      yield return "first-row";
    if (last && row == rows - 1)
      yield return "last-row";
    if (Uses("first-column") && column == 0)
      yield return "first-column";
    if (Uses("last-column") && column == columns - 1)
      yield return "last-column";
    if (Uses("banding-rows"))
      yield return ((row - (first ? 1 : 0)) & 1) == 0 ? "even-rows" : "odd-rows";
    if (Uses("banding-columns"))
      yield return ((column - (Uses("first-column") ? 1 : 0)) & 1) == 0 ? "even-columns" : "odd-columns";
    yield return "body";

    bool Uses(string part) => table[$"table:use-{part}-styles"] == "true";
  }
}
