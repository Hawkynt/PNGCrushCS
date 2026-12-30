using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Visio;

/// <summary>Reads the XML files: packages of Visio 2013 on and the single files before.</summary>
/// <remarks>
/// Both have the same cells. A package writes them as <c>&lt;Cell N="PinX" V="1"/&gt;</c> in sections and
/// rows, a single file as elements of their own name.
/// </remarks>
internal sealed class VisioXml {

  private const string _Relationships = "http://schemas.microsoft.com/visio/2010/relationships/";
  private const string _OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
  private const string _PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships/";

  /// <summary>How deep shapes may lie in one another.</summary>
  private const int _MaximumDepth = 64;

  private const int _MaximumElementDepth = 256;

  /// <summary>The colours of a document that does not state its own.</summary>
  private static readonly int[] _DefaultColours = [
    0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0xFF00FF, 0x00FFFF,
    0x800000, 0x008000, 0x000080, 0x808000, 0x800080, 0x008080, 0xC0C0C0, 0xE6E6E6,
    0xCDCDCD, 0xB3B3B3, 0x9A9A9A, 0x808080, 0x666666, 0x4D4D4D, 0x333333, 0x1A1A1A
  ];

  private readonly Dictionary<string, byte[]> _parts = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<int, int> _colours = [];
  private readonly Dictionary<int, string> _faces = [];
  private readonly VisioDocument _document = new();

  private VisioXml() {
    for (var i = 0; i < _DefaultColours.Length; ++i)
      this._colours[i] = _DefaultColours[i];
  }

  /// <summary>Whether the parts of a package are those of a Visio drawing.</summary>
  private static string? _MainPart(IReadOnlyDictionary<string, byte[]> parts)
    => _RelationsOf(parts, "").Values.FirstOrDefault(relation => relation.Type == _Relationships + "document").Target;

  /// <summary>Whether the list of parts at the end of a package has the drawing's own.</summary>
  public static bool IsPackage(ReadOnlySpan<byte> data) {
    // Most packages that are asked about are something else, so no list is taken apart for them.
    if (data.IndexOf("visio/document.xml"u8) < 0)
      return false;

    try {
      using var archive = new ZipArchive(new MemoryStream(data.ToArray(), false));
      return archive.GetEntry("visio/document.xml") != null;
    } catch (InvalidDataException) {
      return false;
    }
  }

  public static VisioDocument ReadPackage(byte[] data) {
    var reader = new VisioXml();
    foreach (var part in OdgPackage.Read(data))
      reader._parts.TryAdd(part.Name.Replace('\\', '/').TrimStart('/'), part.Data);

    var main = _MainPart(reader._parts) ?? throw new InvalidDataException("The package is not that of a Visio drawing.");
    var root = reader._Load(main) ?? throw new InvalidDataException("The package names a drawing that is not in it.");
    var relations = _RelationsOf(reader._parts, main);
    if (relations.Values.FirstOrDefault(relation => relation.Type == _OfficeRelationships + "theme").Target is { } theme)
      try {
        reader._document.Theme = reader._Load(theme) is { } colours ? new(colours) : null;
      } catch (InvalidDataException) {
        // Without its theme the drawing still has the colours it states.
      }

    reader._Settings(root);
    foreach (var (kind, element) in ((string, string)[])[("masters", "Master"), ("pages", "Page")])
      if (relations.Values.FirstOrDefault(relation => relation.Type == _Relationships + kind).Target is { } list && reader._Load(list) is { } pages)
        reader._Pages(pages, element, _RelationsOf(reader._parts, list));

    foreach (var (type, map) in ((string, Dictionary<string, string>)[])[(_PackageRelationships + "metadata/core-properties", _CoreTexts), (_OfficeRelationships + "extended-properties", _ExtendedTexts)])
      if (_RelationsOf(reader._parts, "").Values.FirstOrDefault(relation => relation.Type == type).Target is { } part)
        try {
          reader._Texts(reader._Load(part), map);
        } catch (InvalidDataException) {
          // What a document says about itself is no reason not to show it.
        }

    return reader._document;
  }

  public static VisioDocument ReadFlat(byte[] data) {
    var reader = new VisioXml();
    var root = _Parse(data, "The file");
    if (root.Name.LocalName != "VisioDocument")
      throw new InvalidDataException("The file is XML, but not a Visio drawing.");

    reader._Settings(root);
    if (_Child(root, "Masters") is { } masters)
      reader._Pages(masters, "Master", []);
    if (_Child(root, "Pages") is { } pages)
      reader._Pages(pages, "Page", []);
    reader._Texts(_Child(root, "DocumentProperties"), _FlatTexts);
    return reader._document;
  }

  private static XElement? _Child(XElement parent, string name) => parent.Elements().FirstOrDefault(element => element.Name.LocalName == name);

  private XElement? _Load(string part) => this._parts.TryGetValue(part, out var data) ? _Parse(data, part) : null;

  private static XElement _Parse(byte[] data, string part) {
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
    try {
      // The tree is walked by recursion here and there, so its depth is looked at first.
      using (var depth = XmlReader.Create(new MemoryStream(data, false), settings))
        while (depth.Read())
          if (depth.Depth > _MaximumElementDepth)
            throw new InvalidDataException($"{part} has deeper elements than any drawing needs.");

      using var reader = XmlReader.Create(new MemoryStream(data, false), settings);
      return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    } catch (XmlException failure) {
      throw new InvalidDataException($"{part} is not well-formed: {failure.Message}", failure);
    }
  }

  /// <summary>What a part refers to, by the names it uses for that.</summary>
  private static Dictionary<string, (string Type, string Target)> _RelationsOf(IReadOnlyDictionary<string, byte[]> parts, string part) {
    var slash = part.LastIndexOf('/') + 1;
    var folder = part[..slash];
    var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
    if (!parts.TryGetValue($"{folder}_rels/{part[slash..]}.rels", out var data))
      return result;

    foreach (var relation in _Parse(data, "The list of relationships").Elements())
      if ((string?)relation.Attribute("Id") is { } id && (string?)relation.Attribute("Target") is { } target && (string?)relation.Attribute("TargetMode") != "External")
        result[id] = ((string?)relation.Attribute("Type") ?? "", Resolved(target));
    return result;

    string Resolved(string target) {
      var steps = new List<string>();
      foreach (var step in (target.StartsWith('/') ? target : folder + target).Split('/'))
        if (step == ".." && steps.Count > 0)
          steps.RemoveAt(steps.Count - 1);
        else if (step is not ("" or "." or ".."))
          steps.Add(Uri.UnescapeDataString(step));
      return string.Join('/', steps);
    }
  }

  #region texts

  private static readonly Dictionary<string, string> _CoreTexts = new(StringComparer.Ordinal) {
    ["title"] = "Title", ["creator"] = "Author", ["description"] = "Description", ["subject"] = "Subject", ["keywords"] = "Keywords", ["created"] = "Creation Time"
  };

  private static readonly Dictionary<string, string> _ExtendedTexts = new(StringComparer.Ordinal) { ["Application"] = "Software" };

  private static readonly Dictionary<string, string> _FlatTexts = new(StringComparer.Ordinal) {
    ["Title"] = "Title", ["Creator"] = "Author", ["Desc"] = "Description", ["Subject"] = "Subject", ["Keywords"] = "Keywords", ["TimeCreated"] = "Creation Time"
  };

  private void _Texts(XElement? properties, Dictionary<string, string> names) {
    foreach (var element in properties?.Elements() ?? [])
      if (names.TryGetValue(element.Name.LocalName, out var keyword) && element.Value.Trim() is { Length: > 0 } text)
        this._document.Texts.Add(new(keyword, text));
  }

  #endregion

  /// <summary>Reads what holds for the whole document: colours, typefaces and style sheets.</summary>
  private void _Settings(XElement root) {
    foreach (var entry in _Child(root, "Colors")?.Elements() ?? [])
      if (_Integer(entry, "IX") is { } index && _Hexadecimal((string?)entry.Attribute("RGB")) is { } colour)
        this._colours[index] = colour;

    var count = 0;
    foreach (var face in (_Child(root, "FaceNames") ?? _Child(root, "Fonts"))?.Elements() ?? [])
      if (((string?)face.Attribute("NameU") ?? (string?)face.Attribute("Name")) is { Length: > 0 } name)
        this._faces[_Integer(face, "ID") ?? count++] = name;

    foreach (var element in _Child(root, "StyleSheets")?.Elements() ?? [])
      if (_Integer(element, "ID") is { } id) {
        var sheet = this._document.Sheets[id] = new() { LineSheet = _Integer(element, "LineStyle"), FillSheet = _Integer(element, "FillStyle"), TextSheet = _Integer(element, "TextStyle") };
        this._Cells(element, sheet.Cells);
        foreach (var (section, row, _, cells) in this._Rows(element))
          if (row == 0 && section is "Character" or "Char")
            sheet.Characters.Lay(cells);
          else if (row == 0 && section is "Paragraph" or "Para")
            sheet.Paragraphs.Lay(cells);
      }
  }

  private static int? _Integer(XElement element, string attribute) => int.TryParse((string?)element.Attribute(attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : null;

  private static int? _Hexadecimal(string? value) => value is ['#', _, _, _, _, _, _] && int.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var colour) ? colour : null;

  private void _Pages(XElement list, string name, Dictionary<string, (string Type, string Target)> relations) {
    foreach (var element in list.Elements().Where(element => element.Name.LocalName == name)) {
      if (_Integer(element, "ID") is not { } id)
        continue;

      var isMaster = name == "Master";
      var page = new VisioPage {
        Id = id,
        Name = (string?)element.Attribute("Name") ?? (string?)element.Attribute("NameU") ?? "",
        IsBackground = (string?)element.Attribute("Background") == "1",
        Background = _Integer(element, "BackPage")
      };
      if (_Child(element, "PageSheet") is { } sheet) {
        page.FillSheet = _Integer(sheet, "FillStyle");
        this._Cells(sheet, page.Cells);
        foreach (var (section, row, _, cells) in this._Rows(sheet))
          if (section == "Layer")
            page.Layers[row] = cells;
      }

      var content = element;
      var own = new Dictionary<string, (string Type, string Target)>();
      if (_Child(element, "Rel") is { } link && _Relation(link, relations) is { } target) {
        if (this._Load(target) is not { } root)
          continue;

        content = root;
        own = _RelationsOf(this._parts, target);
      }

      this._Shapes(content, page.Shapes, own, 0);
      if (isMaster)
        this._document.Masters[id] = page;
      else
        this._document.Pages.Add(page);
    }
  }

  private static string? _Relation(XElement link, Dictionary<string, (string Type, string Target)> relations)
    => link.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "id")?.Value is { } id && relations.TryGetValue(id, out var relation) ? relation.Target : null;

  private void _Shapes(XElement parent, List<VisioShape> shapes, Dictionary<string, (string Type, string Target)> relations, int depth) {
    if (depth > _MaximumDepth)
      throw new InvalidDataException("The drawing has shapes in shapes deeper than any drawing needs.");

    foreach (var element in _Child(parent, "Shapes")?.Elements() ?? [])
      if (element.Name.LocalName == "Shape" && (string?)element.Attribute("Del") != "1")
        shapes.Add(this._Shape(element, relations, depth));
  }

  private VisioShape _Shape(XElement element, Dictionary<string, (string Type, string Target)> relations, int depth) {
    var shape = new VisioShape {
      Id = _Integer(element, "ID") ?? 0,
      Name = (string?)element.Attribute("NameU") ?? (string?)element.Attribute("Name") ?? "",
      Master = _Integer(element, "Master"),
      MasterShape = _Integer(element, "MasterShape"),
      LineSheet = _Integer(element, "LineStyle"),
      FillSheet = _Integer(element, "FillStyle"),
      TextSheet = _Integer(element, "TextStyle"),
      IsGuide = (string?)element.Attribute("Type") == "Guide",
      MergesRows = true
    };
    this._Cells(element, shape.Cells);
    this._Geometries(element, shape);
    foreach (var (section, row, source, cells) in this._Rows(element))
      switch (section) {
        case "Character" or "Char":
          shape.Characters[row] = cells;
          break;
        case "Paragraph" or "Para":
          shape.Paragraphs[row] = cells;
          break;
        case "FillGradient" when (string?)source.Attribute("Del") != "1":
          shape.GradientStops[row] = cells;
          break;
        case "Tabs":
          shape.Tabs[row] = _TabsOf(source);
          break;
      }

    if (_Child(element, "Text") is { } text)
      _Text(text, shape);
    if (_Child(element, "ForeignData") is { } foreign)
      shape.Foreign = this._Foreign(foreign, relations);
    this._Shapes(element, shape.Children, relations, depth + 1);
    return shape;
  }

  /// <summary>The elements of a single file that hold nothing but cells.</summary>
  private static bool _IsGroupOfCells(string name) => name is "XForm" or "TextXForm" or "Line" or "Fill" or "TextBlock" or "Misc" or "Foreign" or "LayerMem" or "PageProps";

  /// <summary>Reads the cells of an element, but not those in its rows.</summary>
  private void _Cells(XElement element, VisioCells cells) {
    foreach (var child in element.Elements())
      if (child.Name.LocalName == "Cell")
        this._Cell(cells, (string?)child.Attribute("N"), (string?)child.Attribute("V"));
      else if (_IsGroupOfCells(child.Name.LocalName))
        foreach (var cell in child.Elements())
          this._Cell(cells, cell.Name.LocalName, cell.Value);
  }

  private void _Cell(VisioCells cells, string? name, string? value) {
    if (name == null || value == null || name == nameof(VisioCell.CodePage) || !Enum.TryParse<VisioCell>(name, out var cell) || !Enum.IsDefined(cell) || char.IsAsciiDigit(name[0]))
      return;

    value = VisioCells.IsText(cell) ? value : value.Trim();
    if (VisioCells.IsColour(cell)) {
      if (value == VisioCells.Themed && cell is VisioCell.LineColor or VisioCell.FillForegnd or VisioCell.FillBkgnd or VisioCell.ShdwForegnd)
        cells.Set(cell, 0, value);
      else if (this._ColourOf(cell, value) is { } colour)
        cells.Set(cell, colour);
      return;
    }

    if (cell == VisioCell.FillGradientEnabled && value == VisioCells.Themed)
      cells.Set(cell, 0, value);
    var isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
    if (cell is VisioCell.Font or VisioCell.BulletFont) {
      var face = value == VisioCells.Themed ? this._document.Theme?.Typeface : isNumber ? this._faces.GetValueOrDefault((int)number) : value;
      if (!string.IsNullOrEmpty(face))
        cells.Set(cell, 0, face);
    } else if (VisioCells.IsText(cell) || cell is VisioCell.A or VisioCell.E && !isNumber)
      cells.Set(cell, isNumber ? number : 0, value);
    else if (isNumber)
      cells.Set(cell, number);
  }

  /// <summary>The colour of a cell, or null where the theme is to say; -1 for no ground behind text.</summary>
  private int? _ColourOf(VisioCell cell, string value) {
    if (_Hexadecimal(value) is { } colour)
      return colour;
    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
      return null;

    // The ground of text counts from one, and has nought for none.
    if (cell == VisioCell.TextBkgnd)
      return index is >= 1 and < 255 && this._colours.TryGetValue(index - 1, out colour) ? colour : -1;
    return this._colours.TryGetValue(index, out colour) ? colour : null;
  }

  /// <summary>The rows of all sections but those of geometry.</summary>
  private IEnumerable<(string Section, int Row, XElement Source, VisioCells Cells)> _Rows(XElement element) {
    foreach (var child in element.Elements()) {
      var name = child.Name.LocalName;
      if (name == "Section" && (string?)child.Attribute("N") is { } section && section != "Geometry") {
        var count = 0;
        foreach (var row in child.Elements())
          if (row.Name.LocalName == "Row") {
            var cells = new VisioCells();
            this._Cells(row, cells);
            var index = _Integer(row, "IX") ?? count;
            count = index + 1;
            yield return (section, index, row, cells);
          }
      } else if (name is "Char" or "Para" or "Tabs" or "Layer") {
        var cells = new VisioCells();
        foreach (var cell in child.Elements())
          this._Cell(cells, cell.Name.LocalName, cell.Value);
        yield return (name, _Integer(child, "IX") ?? 0, child, cells);
      }
    }
  }

  /// <summary>Reads the stops of a set, whose cells carry the number of the stop in their names in packages.</summary>
  private static IReadOnlyList<VisioTab> _TabsOf(XElement row) {
    var stops = new SortedDictionary<int, VisioTab>();
    foreach (var element in row.Elements())
      if (element.Name.LocalName == "Tab") {
        var index = _Integer(element, "IX") ?? stops.Count;
        stops[index] = new(Number(_Child(element, "Position")?.Value), (int)Number(_Child(element, "Alignment")?.Value));
      } else if ((string?)element.Attribute("N") is { } name)
        foreach (var kind in (ReadOnlySpan<string>)["Position", "Alignment"])
          if (name.StartsWith(kind, StringComparison.Ordinal) && int.TryParse(name.AsSpan(kind.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)) {
            var value = Number((string?)element.Attribute("V"));
            var stop = stops.GetValueOrDefault(index);
            stops[index] = kind == "Position" ? stop with { Position = value } : stop with { Alignment = (int)value };
          }

    return [.. stops.Values];

    static double Number(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
  }

  private void _Geometries(XElement element, VisioShape shape) {
    var count = 0;
    foreach (var child in element.Elements()) {
      var isSection = child.Name.LocalName == "Section" && (string?)child.Attribute("N") == "Geometry";
      if (!isSection && child.Name.LocalName != "Geom")
        continue;

      var index = _Integer(child, "IX") ?? count;
      count = index + 1;
      var geometry = shape.Geometries[index] = new() { IsDeleted = (string?)child.Attribute("Del") == "1" };
      var rows = 0;
      foreach (var row in child.Elements()) {
        var name = row.Name.LocalName;
        if (name == "Cell") {
          this._Cell(geometry.Cells, (string?)row.Attribute("N"), (string?)row.Attribute("V"));
          continue;
        }

        if (!isSection && name is "NoFill" or "NoLine" or "NoShow") {
          this._Cell(geometry.Cells, name, row.Value);
          continue;
        }

        var cells = new VisioCells();
        if (isSection)
          this._Cells(row, cells);
        else
          foreach (var cell in row.Elements())
            this._Cell(cells, cell.Name.LocalName, cell.Value);

        var type = isSection ? (string?)row.Attribute("T") : name;
        var number = _Integer(row, "IX") ?? rows + 1;
        rows = number;
        geometry.Rows[number] = new(Enum.TryParse<VisioRowType>(type, out var known) && Enum.IsDefined(known) ? known : VisioRowType.Unknown, cells) {
          IsDeleted = (string?)row.Attribute("Del") == "1",
          Curve = VisioFormulas.Curve(cells.Text(VisioCell.E) ?? cells.Text(VisioCell.A))
        };
      }
    }
  }

  private static void _Text(XElement element, VisioShape shape) {
    var text = new StringBuilder();
    List<VisioRun>[] runs = [shape.CharacterRuns, shape.ParagraphRuns, shape.TabRuns];
    var (starts, rows) = (new int[3], new int[3]);
    Walk(element);
    for (var kind = 0; kind < 3; ++kind)
      runs[kind].Add(new(text.Length - starts[kind], rows[kind]));
    shape.Text = new(text.ToString(), false);

    void Walk(XElement parent) {
      foreach (var node in parent.Nodes())
        if (node is XText { Value: var characters })
          text.Append(characters.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u2028', '\n').Replace('\u2029', '\n'));
        else if (node is XElement child) {
          var kind = child.Name.LocalName switch { "cp" => 0, "pp" => 1, "tp" => 2, _ => -1 };
          if (kind >= 0) {
            if (text.Length > starts[kind])
              runs[kind].Add(new(text.Length - starts[kind], rows[kind]));
            (starts[kind], rows[kind]) = (text.Length, _Integer(child, "IX") ?? 0);
          }

          // Some programs put the characters into the marker instead of behind it; a field holds what it shows.
          Walk(child);
        }
    }
  }

  private VisioForeign _Foreign(XElement element, Dictionary<string, (string Type, string Target)> relations) {
    byte[] data = [];
    if (_Child(element, "Rel") is { } link) {
      if (_Relation(link, relations) is { } target)
        data = this._parts.GetValueOrDefault(target) ?? [];
    } else
      try {
        data = Convert.FromBase64String(string.Concat(element.Nodes().OfType<XText>().Select(text => text.Value)));
      } catch (FormatException) {
        // A broken picture leaves its place empty.
      }

    return VisioPictures.Of(data, (string?)element.Attribute("ForeignType") == "Object");
  }
}
