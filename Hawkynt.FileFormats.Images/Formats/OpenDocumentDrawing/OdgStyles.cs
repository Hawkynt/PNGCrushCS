using System;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>What a style and those it is based on come to, each kind of property by itself.</summary>
internal sealed class OdgStyle {

  /// <summary>A style that states nothing.</summary>
  public static OdgStyle Empty { get; } = new();

  public Dictionary<string, string> Graphic { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, string> Paragraph { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, string> Page { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, string> Table { get; } = new(StringComparer.Ordinal);

  /// <summary>The numbering of the style's paragraphs.</summary>
  public OdgNode? List { get; private set; }

  /// <summary>Where tabulators stop.</summary>
  public OdgNode? TabStops { get; private set; }

  /// <summary>The name of a numbering that stands by itself.</summary>
  public string? ListName { get; private set; }

  /// <summary>How text is set in columns.</summary>
  public OdgNode? Columns { get; private set; }

  /// <summary>The properties of a style laid over those of another.</summary>
  public OdgStyle Over(OdgStyle below) {
    var result = new OdgStyle { List = this.List ?? below.List, TabStops = this.TabStops ?? below.TabStops, Columns = this.Columns ?? below.Columns, ListName = this.ListName ?? below.ListName };
    foreach (var style in (ReadOnlySpan<OdgStyle>)[below, this]) {
      _Lay(style.Graphic, result.Graphic);
      _Lay(style.Paragraph, result.Paragraph);
      _Lay(style.Page, result.Page);
      _Lay(style.Table, result.Table);
      LayText(style.Text, result.Text);
    }

    return result;
  }

  private static void _Lay(Dictionary<string, string> from, Dictionary<string, string> onto) {
    foreach (var (name, value) in from)
      onto[name] = value;
  }

  /// <summary>Lays properties of text over others.</summary>
  /// <remarks>
  /// A size in percent is one of the size below. A colour takes the place of the automatic one and the
  /// other way round, and so does the name of a font of its family's.
  /// </remarks>
  public static void LayText(IReadOnlyDictionary<string, string> from, Dictionary<string, string> onto) {
    if (from.GetValueOrDefault("style:use-window-font-color") == "true")
      onto.Remove("fo:color");
    else if (from.ContainsKey("fo:color"))
      onto.Remove("style:use-window-font-color");
    if (from.ContainsKey("style:font-name") || from.ContainsKey("fo:font-family")) {
      onto.Remove("style:font-name");
      onto.Remove("fo:font-family");
    }

    foreach (var (name, value) in from)
      onto[name] = name == "fo:font-size" && OdgUnits.Percent(value) is { } share
        ? ((OdgUnits.Length(onto.GetValueOrDefault(name)) ?? 18 * OdgUnits.PerPoint) / OdgUnits.PerPoint * share).ToString(CultureInfo.InvariantCulture) + "pt"
        : value;
  }

  /// <summary>Reads what one style element states itself.</summary>
  public static OdgStyle Of(OdgNode element) {
    var style = new OdgStyle { ListName = element["style:list-style-name"] is { Length: > 0 } list ? list : null };
    foreach (var child in element.Children) {
      ReadOnlySpan<Dictionary<string, string>> targets = child.Name switch {
        "style:graphic-properties" or "loext:graphic-properties" => [style.Graphic],
        "style:text-properties" => [style.Text],
        "style:paragraph-properties" => [style.Paragraph],
        "style:drawing-page-properties" => [style.Page],
        "style:table-properties" or "style:table-cell-properties" or "style:table-row-properties" or "style:table-column-properties" => [style.Table],
        // StarOffice did not tell the kinds apart.
        "style:properties" => [style.Graphic, style.Text, style.Paragraph, style.Page, style.Table],
        _ => []
      };
      foreach (var target in targets)
        _Lay(new(child.Attributes, StringComparer.Ordinal), target);

      if (targets.IsEmpty)
        continue;

      style.List = child.Child("text:list-style") ?? style.List;
      style.TabStops = child.Child("style:tab-stops") ?? style.TabStops;
      style.Columns = child.Child("style:columns") ?? style.Columns;
    }

    return style;
  }
}

/// <summary>The styles a document defines, by name.</summary>
/// <remarks>
/// Automatic styles belong to the part they stand in: one of the same name in the other part is
/// another style. Each part therefore has a table of its own in front of the common one.
/// </remarks>
internal sealed class OdgStyles(OdgStyles? common = null) {

  /// <summary>How many styles may be based on one another.</summary>
  private const int _MaximumDepth = 64;

  private readonly Dictionary<(string Family, string Name), OdgNode> _elements = [];
  private readonly Dictionary<(string Family, string Name), OdgStyle> _resolved = [];

  /// <summary>Adds the children of <c>office:styles</c> and the elements like it.</summary>
  public void Add(OdgNode? container) {
    foreach (var element in container?.Children ?? [])
      switch (element.Name) {
        case "style:style":
          this._elements.TryAdd((_FamilyOf(element), element["style:name"] ?? ""), element);
          break;
        case "style:default-style":
          this._elements.TryAdd((_FamilyOf(element), ""), element);
          break;
        // StarOffice called the layouts of pages page masters.
        case "style:page-master":
          this._elements.TryAdd(("style:page-layout", element["style:name"] ?? ""), element);
          break;
        case "":
          break;
        default:
          this._elements.TryAdd((element.Name, element["draw:name"] ?? element["style:name"] ?? element["text:style-name"] ?? element["table:name"] ?? ""), element);
          break;
      }
  }

  /// <summary>The family of a style; StarOffice wrote the one of shapes in the plural.</summary>
  private static string _FamilyOf(OdgNode element) => element["style:family"] is { } family ? family == "graphics" ? "graphic" : family : "";

  /// <summary>An element other than a style, such as a gradient or the layout of a page.</summary>
  public OdgNode? Find(string element, string? name)
    => name == null ? null : this._elements.GetValueOrDefault((element, name)) ?? common?.Find(element, name);

  /// <summary>What a style comes to; an unknown one comes to what its family always has.</summary>
  public OdgStyle Resolve(string family, string? name) => this._Resolve(family, name ?? "", 0);

  private OdgStyle _Resolve(string family, string name, int depth) {
    if (this._resolved.TryGetValue((family, name), out var known))
      return known;

    if (this._elements.GetValueOrDefault((family, name)) is not { } element)
      return common?._Resolve(family, name, depth) ?? (name == "" ? OdgStyle.Empty : this._Resolve(family, "", depth));

    var own = OdgStyle.Of(element);
    if (name != "" && depth < _MaximumDepth)
      own = own.Over(this._Resolve(element["style:parent-style-family"] ?? family, element["style:parent-style-name"] ?? "", depth + 1));

    return this._resolved[(family, name)] = own;
  }
}
