using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.Visio;

/// <summary>What a shape comes to once everything it inherits is laid under it.</summary>
internal sealed class VisioLook {

  /// <summary>How many style sheets may be based on one another.</summary>
  private const int _MaximumSheets = 32;

  /// <summary>Stands for the colour scheme of the page.</summary>
  private const int _SchemeOfPage = 65534;

  private readonly VisioDocument _document;
  private readonly VisioShape _shape;
  private readonly VisioShape? _master;
  private readonly VisioCells _character = new(), _paragraph = new();

  /// <summary>The cells of the shape, without those of its rows.</summary>
  public VisioCells Cells { get; } = new();

  /// <summary>The master shapes in this one are instances of, unless they say otherwise.</summary>
  public int? Master { get; }

  /// <summary>The colour scheme for the shapes in this one.</summary>
  public int? Scheme { get; }

  public VisioText? Text { get; }
  public VisioForeign? Foreign => this._shape.Foreign is { Data.Length: > 0 } own ? own : this._master?.Foreign ?? this._shape.Foreign;
  public IReadOnlyList<string> Fields => this._shape.Fields.Count > 0 ? this._shape.Fields : this._master?.Fields ?? [];
  public IReadOnlyList<VisioRun> CharacterRuns => _Own(this._shape.CharacterRuns, this._master?.CharacterRuns);
  public IReadOnlyList<VisioRun> ParagraphRuns => _Own(this._shape.ParagraphRuns, this._master?.ParagraphRuns);
  public IReadOnlyList<VisioRun> TabRuns => _Own(this._shape.TabRuns, this._master?.TabRuns);

  private static IReadOnlyList<VisioRun> _Own(List<VisioRun> own, List<VisioRun>? below) => own.Count > 0 ? own : below ?? [];

  /// <summary>Works out a shape.</summary>
  /// <param name="document">The drawing.</param>
  /// <param name="page">The page it is on.</param>
  /// <param name="shape">The shape.</param>
  /// <param name="around">The shape around it, or null.</param>
  public VisioLook(VisioDocument document, VisioPage page, VisioShape shape, VisioLook? around) {
    (this._document, this._shape) = (document, shape);
    this.Master = shape.Master ?? around?.Master;
    this._master = _MasterOf(document, shape, this.Master);
    this.Scheme = (int?)shape.Cells.Number(VisioCell.ColorSchemeIndex) ?? (int?)this._master?.Cells.Number(VisioCell.ColorSchemeIndex) ?? around?.Scheme;

    this.Cells.Lay(this._master?.Cells, _IsNoStyle);
    this.Cells.Lay(shape.Cells, _IsNoStyle);

    foreach (var layer in this._Layers(sheet => sheet.LineSheet, shape => shape.LineSheet))
      this.Cells.Lay(layer, VisioCells.IsOfLine);

    // A shape with a sheet for its area takes nothing of that from its master.
    foreach (var layer in this._Layers(sheet => sheet.FillSheet, shape => shape.FillSheet, shape.FillSheet == null))
      this.Cells.Lay(layer, VisioCells.IsOfFill);

    foreach (var layer in this._Layers(sheet => sheet.TextSheet, shape => shape.TextSheet))
      this.Cells.Lay(layer, VisioCells.IsOfTextBlock);

    foreach (var one in (ReadOnlySpan<VisioShape?>)[this._master, shape]) {
      foreach (var sheet in this._Chain(one?.TextSheet, sheet => sheet.TextSheet)) {
        this._character.Lay(sheet.Characters);
        this._paragraph.Lay(sheet.Paragraphs);
      }

      if (one is { MergesRows: true }) {
        this._character.Lay(_Default(one.Characters));
        this._paragraph.Lay(_Default(one.Paragraphs));
      }
    }

    this.Text = shape.Text ?? this._master?.Text;

    var scheme = this.Scheme is null or _SchemeOfPage ? _SchemeOf(document, page) : this.Scheme;
    this._TakeTheme(scheme == 0 ? null : document.Theme, page.Cells.Integer(VisioCell.VariationColorIndex), page.Cells.Integer(VisioCell.VariationStyleIndex));
  }

  /// <summary>The ramp the theme fills the shape with, or null.</summary>
  public VisioThemeFill? ThemeRamp { get; private set; }

  /// <summary>Gives the colours that are left to the theme what the quick styles say.</summary>
  private void _TakeTheme(VisioTheme? theme, int colours, int styles) {
    const int firstStyle = 100;
    var line = theme?.Colour(this.Cells.Integer(VisioCell.QuickStyleLineColor, firstStyle), colours);
    var fill = theme?.Colour(this.Cells.Integer(VisioCell.QuickStyleFillColor, firstStyle), colours);
    if (this.Cells.Text(VisioCell.FillForegnd) == VisioCells.Themed && theme?.Fill(this.Cells.Integer(VisioCell.QuickStyleFillMatrix, firstStyle), styles, fill) is { } style) {
      if (style.Stops.Count > 1 && this.Cells.Text(VisioCell.FillGradientEnabled) == VisioCells.Themed)
        this.ThemeRamp = style;
      this.Cells.Set(VisioCell.FillForegnd, style.Stops[0].Colour);
    }

    Take(VisioCell.LineColor, theme?.Line(this.Cells.Integer(VisioCell.QuickStyleLineMatrix, firstStyle), styles, line, this.Cells.Number(VisioCell.BeginX) != null) ?? line, 0x000000);
    Take(VisioCell.FillForegnd, fill, 0xFFFFFF);
    Take(VisioCell.FillBkgnd, fill, 0xFFFFFF);
    Take(VisioCell.ShdwForegnd, theme?.Colour(this.Cells.Integer(VisioCell.QuickStyleShadowColor, firstStyle), colours), 0x000000);

    // Without a theme the style sheet all others are based on has the colours.
    void Take(VisioCell cell, int? colour, int otherwise) {
      if (this.Cells.Text(cell) == VisioCells.Themed)
        this.Cells.Set(cell, colour ?? (this._document.Sheets.TryGetValue(0, out var root) && root.Cells.Text(cell) == null ? root.Cells.Number(cell, otherwise) : otherwise));
    }
  }

  private static bool _IsNoStyle(VisioCell cell) => !VisioCells.IsOfLine(cell) && !VisioCells.IsOfFill(cell) && !VisioCells.IsOfTextBlock(cell);

  /// <summary>The row the others are based on.</summary>
  private static VisioCells? _Default(SortedDictionary<int, VisioCells> rows) => rows.GetValueOrDefault(0) ?? rows.Values.FirstOrDefault();

  /// <summary>The cells for one kind of thing from the farthest that has a say to the shape itself.</summary>
  private IEnumerable<VisioCells> _Layers(Func<VisioSheet, int?> based, Func<VisioShape, int?> of, bool hasMaster = true) {
    if (hasMaster && this._master != null) {
      foreach (var sheet in this._Chain(of(this._master), based))
        yield return sheet.Cells;
      yield return this._master.Cells;
    }

    foreach (var sheet in this._Chain(of(this._shape), based))
      yield return sheet.Cells;
    yield return this._shape.Cells;
  }

  /// <summary>A style sheet and those it is based on, the last of these first.</summary>
  private IReadOnlyList<VisioSheet> _Chain(int? id, Func<VisioSheet, int?> based) {
    var chain = new List<VisioSheet>();
    while (id is { } number && chain.Count < _MaximumSheets && this._document.Sheets.TryGetValue(number, out var sheet) && !chain.Contains(sheet)) {
      chain.Insert(0, sheet);
      id = based(sheet);
    }

    return chain;
  }

  private static int? _SchemeOf(VisioDocument document, VisioPage page) {
    if (page.Cells.Number(VisioCell.ColorSchemeIndex) is { } own)
      return (int)own;

    var id = page.FillSheet ?? 0;
    for (var i = 0; i < _MaximumSheets && document.Sheets.TryGetValue(id, out var sheet); ++i) {
      if (sheet.Cells.Number(VisioCell.ColorSchemeIndex) is { } scheme)
        return (int)scheme;
      if (sheet.FillSheet is not { } next)
        break;
      id = next;
    }

    return null;
  }

  private static VisioShape? _MasterOf(VisioDocument document, VisioShape shape, int? master) {
    if (master is not { } id || !document.Masters.TryGetValue(id, out var page))
      return null;

    // A shape in the master itself is no instance of it.
    var found = shape.MasterShape is { } number ? _Find(page.Shapes, number) : shape.Master != null ? page.Shapes.FirstOrDefault() : null;
    return ReferenceEquals(found, shape) ? null : found;
  }

  private static VisioShape? _Find(List<VisioShape> shapes, int id) {
    foreach (var shape in shapes)
      if ((shape.Id == id ? shape : _Find(shape.Children, id)) is { } found)
        return found;

    return null;
  }

  /// <summary>How the characters of a row look.</summary>
  public VisioCells CharacterRow(int row) => this._Row(this._character, row, shape => shape.Characters);

  /// <summary>How the paragraphs of a row are laid out.</summary>
  public VisioCells ParagraphRow(int row) => this._Row(this._paragraph, row, shape => shape.Paragraphs);

  private VisioCells _Row(VisioCells below, int row, Func<VisioShape, SortedDictionary<int, VisioCells>> rows) {
    var result = new VisioCells().Lay(below);
    if (this._master != null && (this._shape.MergesRows || rows(this._shape).Count == 0))
      result.Lay(rows(this._master).GetValueOrDefault(row));
    return result.Lay(rows(this._shape).GetValueOrDefault(row));
  }

  public IReadOnlyList<VisioTab> Tabs(int row) => this._shape.Tabs.GetValueOrDefault(row) ?? this._master?.Tabs.GetValueOrDefault(row) ?? [];

  /// <summary>The stops of the area's gradient.</summary>
  public IReadOnlyList<VisioCells> GradientStops
    => [.. _Merged(this._shape.GradientStops.Count > 0 || this._shape.FillSheet != null ? null : this._master?.GradientStops, this._shape.GradientStops).Values.Where(stop => stop.Has(VisioCell.GradientStopColor))];

  private static SortedDictionary<int, VisioCells> _Merged(SortedDictionary<int, VisioCells>? below, SortedDictionary<int, VisioCells> own) {
    var result = new SortedDictionary<int, VisioCells>(own);
    foreach (var (row, cells) in below ?? [])
      result[row] = own.TryGetValue(row, out var over) ? over.Over(cells) : cells;
    return result;
  }

  /// <summary>The sections of the outline with the cells that say what each is for, and their rows.</summary>
  public IEnumerable<(VisioCells Cells, IReadOnlyList<VisioRow> Rows)> Geometries {
    get {
      var own = this._shape.Geometries;
      var master = this._master?.Geometries;
      if (!this._shape.MergesRows) {
        // Sections of an old file replace those of the master altogether, if they draw anything.
        var draws = master == null || own.Values.Any(section => !section.Cells.IsSet(VisioCell.NoShow) && section.Rows.Count > 0);
        foreach (var (index, section) in draws ? own : master!)
          yield return (section.Cells, _WithCurves(section, draws ? master?.GetValueOrDefault(index) : null));
        yield break;
      }

      foreach (var index in own.Keys.Union(master?.Keys ?? Enumerable.Empty<int>()).Order()) {
        var over = own.GetValueOrDefault(index);
        var below = master?.GetValueOrDefault(index);
        if ((over ?? below)!.IsDeleted)
          continue;

        if (over == null || below == null) {
          var only = (over ?? below)!;
          yield return (only.Cells, [.. only.Rows.Values.Where(row => !row.IsDeleted)]);
          continue;
        }

        var rows = new SortedDictionary<int, VisioRow>(below.Rows);
        foreach (var (number, row) in over.Rows)
          rows[number] = below.Rows.TryGetValue(number, out var under) && (row.Type == under.Type || row.Type == VisioRowType.Unknown)
            ? new(under.Type, row.Cells.Over(under.Cells)) { IsDeleted = row.IsDeleted, Curve = row.Curve ?? under.Curve }
            : row;
        yield return (over.Cells.Over(below.Cells), [.. rows.Values.Where(row => !row.IsDeleted)]);
      }
    }
  }

  private static IReadOnlyList<VisioRow> _WithCurves(VisioGeometry section, VisioGeometry? master) {
    if (master == null || !section.Rows.Values.Any(row => row.IsCurveOfMaster))
      return [.. section.Rows.Values];

    var curves = master.Rows.Values.ToLookup(row => row.Id, row => row.Curve);
    return [.. section.Rows.Values.Select(row => row.IsCurveOfMaster && curves[row.Id].FirstOrDefault() is { } curve ? row with { Curve = curve } : row)];
  }
}
