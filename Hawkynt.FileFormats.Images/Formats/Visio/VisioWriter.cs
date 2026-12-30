using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing;
using FileFormat.Png;

namespace FileFormat.Visio;

/// <summary>Writes drawings.</summary>
public static class VisioWriter {

  private const double _PixelsPerInch = 96;
  private const string _DocumentPart = "visio/document.xml", _PagesPart = "visio/pages/pages.xml", _CorePart = "docProps/core.xml", _ApplicationPart = "docProps/app.xml";

  private static readonly XNamespace _Main = "http://schemas.microsoft.com/office/visio/2012/main";
  private static readonly XNamespace _Flat = "http://schemas.microsoft.com/visio/2003/core";
  private static readonly XNamespace _Types = "http://schemas.openxmlformats.org/package/2006/content-types";
  private static readonly XNamespace _Relations = "http://schemas.openxmlformats.org/package/2006/relationships";
  private static readonly XNamespace _References = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
  private static readonly XNamespace _Core = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
  private static readonly XNamespace _Dublin = "http://purl.org/dc/elements/1.1/";
  private static readonly XNamespace _DublinTerms = "http://purl.org/dc/terms/";
  private static readonly XNamespace _Instance = "http://www.w3.org/2001/XMLSchema-instance";
  private static readonly XNamespace _Extended = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

  /// <summary>A page and the shape on it: how wide and high both are, in inches.</summary>
  private readonly record struct Sheet(int Number, double Width, double Height, byte[] Picture) {
    public string Name => string.Create(CultureInfo.InvariantCulture, $"Page-{this.Number}");
    public string PicturePart => string.Create(CultureInfo.InvariantCulture, $"visio/media/image{this.Number}.png");
    public string Part => string.Create(CultureInfo.InvariantCulture, $"visio/pages/page{this.Number}.xml");
    public string Reference => string.Create(CultureInfo.InvariantCulture, $"rId{this.Number}");
  }

  public static byte[] ToBytes(VisioFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data[..];
  }

  /// <summary>Makes the file of a drawing with a page for every picture.</summary>
  internal static byte[] Assemble(IReadOnlyList<RawImage> images, VisioKind kind) {
    var sheets = images.Select((image, index) => new Sheet(index + 1, image.Width / _PixelsPerInch, image.Height / _PixelsPerInch, PngWriter.ToBytes(PngFile.FromRawImage(image)))).ToArray();
    var texts = _TextsOf(images[0]);
    return kind == VisioKind.Xml ? _Bytes(_FlatDocument(sheets, texts)) : _Package(sheets, texts);
  }

  /// <summary>What the document can say about itself, without the characters XML does not have.</summary>
  private static Dictionary<string, string> _TextsOf(RawImage image) {
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var (keyword, text) in (image.Metadata?.TextEntries ?? []).Select(entry => (entry.Keyword, Text: _Clean(entry.Text))))
      if (text != "")
        result.TryAdd(keyword, text);

    // Dates have to be ones.
    if (result.Remove("Creation Time", out var written) && DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created))
      result["Creation Time"] = created.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    return result;
  }

  private static string _Clean(string text) {
    var result = new StringBuilder(text.Length);
    for (var i = 0; i < text.Length; ++i)
      if (XmlConvert.IsXmlChar(text[i]))
        result.Append(text[i]);
      else if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
        result.Append(text[i]).Append(text[++i]);
    return result.ToString().Trim();
  }

  private static string _Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);

  private static byte[] _Bytes(XElement root) {
    using var memory = new MemoryStream();
    using (var writer = XmlWriter.Create(memory, new() { Encoding = new UTF8Encoding(false) }))
      new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(writer);
    return memory.ToArray();
  }

  /// <summary>The cells of the page.</summary>
  private static (string Name, string Value)[] _PageCells(Sheet sheet) => [
    ("PageWidth", _Number(sheet.Width)), ("PageHeight", _Number(sheet.Height)), ("ShdwOffsetX", "0"), ("ShdwOffsetY", "0"),
    ("PageScale", "1"), ("DrawingScale", "1"), ("DrawingSizeType", "3"), ("DrawingScaleType", "0")
  ];

  /// <summary>The cells that lay the picture over its page.</summary>
  private static (string Name, string Value)[] _PlaceCells(Sheet sheet) => [
    ("PinX", _Number(sheet.Width / 2)), ("PinY", _Number(sheet.Height / 2)), ("Width", _Number(sheet.Width)), ("Height", _Number(sheet.Height)),
    ("LocPinX", _Number(sheet.Width / 2)), ("LocPinY", _Number(sheet.Height / 2)), ("Angle", "0"), ("FlipX", "0"), ("FlipY", "0"), ("ResizeMode", "0")
  ];

  private static (string Name, string Value)[] _PictureCells(Sheet sheet) => [("ImgOffsetX", "0"), ("ImgOffsetY", "0"), ("ImgWidth", _Number(sheet.Width)), ("ImgHeight", _Number(sheet.Height))];

  #region package

  private static byte[] _Package(Sheet[] sheets, Dictionary<string, string> texts) {
    List<(string Name, string Type, byte[] Data)> parts = [
      (_DocumentPart, "application/vnd.ms-visio.drawing.main+xml", _Bytes(new XElement(_Main + "VisioDocument", new XAttribute(XNamespace.Xmlns + "r", _References),
        new XElement(_Main + "DocumentSettings", new XAttribute("TopPage", 0), new XAttribute("DefaultTextStyle", 0), new XAttribute("DefaultLineStyle", 0), new XAttribute("DefaultFillStyle", 0)),
        new XElement(_Main + "StyleSheets", new XElement(_Main + "StyleSheet", new XAttribute("ID", 0), new XAttribute("NameU", "No Style"), new XAttribute("Name", "No Style"),
          _Cells([("EnableLineProps", "1"), ("EnableFillProps", "1"), ("EnableTextProps", "1"), ("LineWeight", "0.01"), ("LineColor", "0"), ("LinePattern", "1"), ("FillForegnd", "1"), ("FillBkgnd", "0"), ("FillPattern", "1")])))))),
      (_PagesPart, "application/vnd.ms-visio.pages+xml", _Bytes(new XElement(_Main + "Pages", new XAttribute(XNamespace.Xmlns + "r", _References), sheets.Select(sheet =>
        new XElement(_Main + "Page", new XAttribute("ID", sheet.Number - 1), new XAttribute("NameU", sheet.Name), new XAttribute("Name", sheet.Name),
          new XElement(_Main + "PageSheet", new XAttribute("LineStyle", 0), new XAttribute("FillStyle", 0), new XAttribute("TextStyle", 0), _Cells(_PageCells(sheet))),
          new XElement(_Main + "Rel", new XAttribute(_References + "id", sheet.Reference))))))),
      (_CorePart, "application/vnd.openxmlformats-package.core-properties+xml", _Bytes(_CoreProperties(texts))),
      (_ApplicationPart, "application/vnd.openxmlformats-officedocument.extended-properties+xml", _Bytes(new XElement(_Extended + "Properties", _Element(_Extended + "Application", texts, "Software"))))
    ];
    parts.AddRange(sheets.Select(sheet => (sheet.Part, "application/vnd.ms-visio.page+xml", _Bytes(_PageContents(sheet)))));

    const string visio = "http://schemas.microsoft.com/visio/2010/relationships/";
    return OdgPackage.Write([
      new("[Content_Types].xml", _Bytes(new XElement(_Types + "Types", _Default("png", "image/png"), _Default("rels", "application/vnd.openxmlformats-package.relationships+xml"), _Default("xml", "application/xml"),
        parts.Select(part => new XElement(_Types + "Override", new XAttribute("PartName", "/" + part.Name), new XAttribute("ContentType", part.Type)))))),
      _RelationsOf("_rels/.rels", ("rId1", visio + "document", _DocumentPart), ("rId2", "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", _CorePart), ("rId3", _References.NamespaceName + "/extended-properties", _ApplicationPart)),
      _RelationsOf("visio/_rels/document.xml.rels", ("rId1", visio + "pages", "pages/pages.xml")),
      _RelationsOf("visio/pages/_rels/pages.xml.rels", [.. sheets.Select(sheet => (sheet.Reference, visio + "page", Path.GetFileName(sheet.Part)))]),
      .. sheets.Select(sheet => _RelationsOf($"visio/pages/_rels/{Path.GetFileName(sheet.Part)}.rels", ("rId1", _References.NamespaceName + "/image", "../media/" + Path.GetFileName(sheet.PicturePart)))),
      .. parts.Select(part => new OdgPart(part.Name, part.Data)),
      .. sheets.Select(sheet => new OdgPart(sheet.PicturePart, sheet.Picture))
    ]);
  }

  private static XElement _Default(string extension, string type) => new(_Types + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", type));

  private static OdgPart _RelationsOf(string name, params (string Id, string Type, string Target)[] relations)
    => new(name, _Bytes(new XElement(_Relations + "Relationships", relations.Select(relation => new XElement(_Relations + "Relationship", new XAttribute("Id", relation.Id), new XAttribute("Type", relation.Type), new XAttribute("Target", relation.Target))))));

  private static IEnumerable<XElement> _Cells(IEnumerable<(string Name, string Value)> cells) => cells.Select(cell => new XElement(_Main + "Cell", new XAttribute("N", cell.Name), new XAttribute("V", cell.Value)));

  private static XElement _PageContents(Sheet sheet) => new(_Main + "PageContents", new XAttribute(XNamespace.Xmlns + "r", _References),
    new XElement(_Main + "Shapes", new XElement(_Main + "Shape", new XAttribute("ID", 1), new XAttribute("Type", "Foreign"), new XAttribute("LineStyle", 0), new XAttribute("FillStyle", 0), new XAttribute("TextStyle", 0),
      _Cells([.. _PlaceCells(sheet), .. _PictureCells(sheet), ("LinePattern", "0"), ("FillPattern", "0")]),
      new XElement(_Main + "ForeignData", new XAttribute("ForeignType", "Bitmap"), new XAttribute("CompressionType", "PNG"), new XElement(_Main + "Rel", new XAttribute(_References + "id", "rId1"))))));

  private static XElement _CoreProperties(Dictionary<string, string> texts) => new(_Core + "coreProperties",
    new XAttribute(XNamespace.Xmlns + "dc", _Dublin), new XAttribute(XNamespace.Xmlns + "dcterms", _DublinTerms), new XAttribute(XNamespace.Xmlns + "xsi", _Instance),
    _Element(_Dublin + "title", texts, "Title"), _Element(_Dublin + "subject", texts, "Subject"), _Element(_Dublin + "creator", texts, "Author"), _Element(_Core + "keywords", texts, "Keywords"), _Element(_Dublin + "description", texts, "Description"),
    texts.TryGetValue("Creation Time", out var created) ? new XElement(_DublinTerms + "created", new XAttribute(_Instance + "type", "dcterms:W3CDTF"), created) : null);

  private static XElement? _Element(XName name, Dictionary<string, string> texts, string keyword) => texts.TryGetValue(keyword, out var text) ? new(name, text) : null;

  #endregion

  #region single file

  private static XElement _FlatDocument(Sheet[] sheets, Dictionary<string, string> texts) => new(_Flat + "VisioDocument", new XAttribute(XNamespace.Xml + "space", "preserve"),
    new XElement(_Flat + "DocumentProperties", _Element(_Flat + "Title", texts, "Title"), _Element(_Flat + "Subject", texts, "Subject"), _Element(_Flat + "Creator", texts, "Author"),
      _Element(_Flat + "Keywords", texts, "Keywords"), _Element(_Flat + "Desc", texts, "Description"), _Element(_Flat + "TimeCreated", texts, "Creation Time")),
    new XElement(_Flat + "DocumentSettings", new XAttribute("TopPage", 0), new XAttribute("DefaultTextStyle", 0), new XAttribute("DefaultLineStyle", 0), new XAttribute("DefaultFillStyle", 0)),
    new XElement(_Flat + "StyleSheets", new XElement(_Flat + "StyleSheet", new XAttribute("ID", 0), new XAttribute("NameU", "No Style"), new XAttribute("Name", "No Style"),
      _Group("StyleProp", [("EnableLineProps", "1"), ("EnableFillProps", "1"), ("EnableTextProps", "1")]))),
    new XElement(_Flat + "Pages", sheets.Select(sheet => new XElement(_Flat + "Page", new XAttribute("ID", sheet.Number - 1), new XAttribute("NameU", sheet.Name), new XAttribute("Name", sheet.Name),
      new XElement(_Flat + "PageSheet", new XAttribute("LineStyle", 0), new XAttribute("FillStyle", 0), new XAttribute("TextStyle", 0), _Group("PageProps", _PageCells(sheet))),
      new XElement(_Flat + "Shapes", new XElement(_Flat + "Shape", new XAttribute("ID", 1), new XAttribute("Type", "Foreign"), new XAttribute("LineStyle", 0), new XAttribute("FillStyle", 0), new XAttribute("TextStyle", 0),
        _Group("XForm", _PlaceCells(sheet)), _Group("Line", [("LinePattern", "0")]), _Group("Fill", [("FillPattern", "0")]), _Group("Foreign", _PictureCells(sheet)),
        new XElement(_Flat + "ForeignData", new XAttribute("ForeignType", "Bitmap"), new XAttribute("CompressionType", "PNG"), Convert.ToBase64String(sheet.Picture))))))));

  private static XElement _Group(string name, IEnumerable<(string Name, string Value)> cells) => new(_Flat + name, cells.Select(cell => new XElement(_Flat + cell.Name, cell.Value)));

  #endregion
}
