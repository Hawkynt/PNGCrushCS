using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Writes drawings.</summary>
public static class OpenDocumentDrawingWriter {

  /// <summary>The longest side of a page in centimetres; LibreOffice cuts longer ones off.</summary>
  private const double _LongestSide = 300;

  /// <summary>The shortest side of a page in centimetres, below which lengths would round to nothing.</summary>
  private const double _ShortestSide = 0.01;

  private static readonly (string Prefix, string Space)[] _OasisSpaces = [
    ("office", "urn:oasis:names:tc:opendocument:xmlns:office:1.0"), ("style", "urn:oasis:names:tc:opendocument:xmlns:style:1.0"),
    ("draw", "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"), ("fo", "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"),
    ("svg", "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"), ("xlink", "http://www.w3.org/1999/xlink"),
    ("dc", "http://purl.org/dc/elements/1.1/"), ("meta", "urn:oasis:names:tc:opendocument:xmlns:meta:1.0")
  ];

  private static readonly (string Prefix, string Space)[] _StarOfficeSpaces = [
    ("office", "http://openoffice.org/2000/office"), ("style", "http://openoffice.org/2000/style"),
    ("draw", "http://openoffice.org/2000/drawing"), ("fo", "http://www.w3.org/1999/XSL/Format"),
    ("svg", "http://www.w3.org/2000/svg"), ("xlink", "http://www.w3.org/1999/xlink"),
    ("dc", "http://purl.org/dc/elements/1.1/"), ("meta", "http://openoffice.org/2000/meta")
  ];

  public static byte[] ToBytes(OpenDocumentDrawingFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data[..];
  }

  /// <summary>Makes the file of a drawing with a page for every picture.</summary>
  /// <remarks>LibreOffice only takes the size of a page from files that have common styles, even if there are none.</remarks>
  internal static byte[] Assemble(IReadOnlyList<RawImage> images, OpenDocumentDrawingKind kind) {
    var pictures = images.Select(image => PngWriter.ToBytes(PngFile.FromRawImage(image))).ToArray();
    var sizes = images.Select(image => _PageOf(image.Width, image.Height)).ToArray();
    var texts = images[0].Metadata?.TextEntries ?? [];

    // Pages of one size share their layout.
    var layouts = sizes.Distinct().ToList();
    if (kind == OpenDocumentDrawingKind.Flat)
      return _Xml(kind, "office:document", writer => {
        _Meta(writer, texts, kind);
        _Element(writer, "office:styles");
        writer.WriteStartElement("office:automatic-styles");
        _Layouts(writer, layouts, kind);
        _PageStyles(writer, kind);
        writer.WriteEndElement();
        _Masters(writer, layouts.Count, kind);
        _Pages(writer, sizes, layouts, kind, pictures);
      });

    List<OdgPart> parts = [
      new(OdgNames.MimeTypePart, Encoding.ASCII.GetBytes(OdgNames.TypeOf(kind))),
      new(OdgNames.ContentPart, _Xml(kind, "office:document-content", writer => {
        writer.WriteStartElement("office:automatic-styles");
        _PageStyles(writer, kind);
        writer.WriteEndElement();
        _Pages(writer, sizes, layouts, kind, null);
      })),
      new(OdgNames.StylesPart, _Xml(kind, "office:document-styles", writer => {
        _Element(writer, "office:styles");
        writer.WriteStartElement("office:automatic-styles");
        _Layouts(writer, layouts, kind);
        _GroundStyle(writer);
        writer.WriteEndElement();
        _Masters(writer, layouts.Count, kind);
      }))
    ];
    if (texts.Count > 0)
      parts.Add(new(OdgNames.MetaPart, _Xml(kind, "office:document-meta", writer => _Meta(writer, texts, kind))));
    parts.AddRange(pictures.Select((picture, index) => new OdgPart(_PictureName(index), picture)));
    parts.Add(new(OdgNames.ManifestPart, _Manifest(parts, kind)));
    return OdgPackage.Write(parts);
  }

  private static string _PictureName(int index) => $"Pictures/image{index + 1}.png";

  /// <summary>The size of the page for a picture, in centimetres.</summary>
  private static (string Width, string Height) _PageOf(int width, int height) {
    const double perPixel = OdgUnits.PerPixel / 1000;
    var scale = Math.Min(perPixel, _LongestSide / Math.Max(width, height));
    return (Length(width * scale), Length(height * scale));

    static string Length(double value) => Math.Max(value, _ShortestSide).ToString("0.######", CultureInfo.InvariantCulture) + "cm";
  }

  private static byte[] _Xml(OpenDocumentDrawingKind kind, string root, Action<XmlWriter> write) {
    using var memory = new MemoryStream();
    using (var writer = _Writer(memory)) {
      writer.WriteStartElement(root);
      var isStarOffice = kind == OpenDocumentDrawingKind.StarOffice;
      foreach (var (prefix, space) in isStarOffice ? _StarOfficeSpaces : _OasisSpaces)
        writer.WriteAttributeString("xmlns:" + prefix, space);
      writer.WriteAttributeString("office:version", isStarOffice ? "1.0" : "1.3");
      if (isStarOffice && root != "office:document-meta")
        writer.WriteAttributeString("office:class", "drawing");
      if (kind == OpenDocumentDrawingKind.Flat)
        writer.WriteAttributeString("office:mimetype", OdgNames.TypeOf(kind));
      write(writer);
      writer.WriteEndElement();
    }

    return memory.ToArray();
  }

  private static XmlTextWriter _Writer(Stream stream) {
    var writer = new XmlTextWriter(stream, new UTF8Encoding(false));
    writer.WriteStartDocument();
    return writer;
  }

  private static void _Element(XmlWriter writer, string name, params ReadOnlySpan<(string Name, string Value)> attributes) {
    writer.WriteStartElement(name);
    foreach (var (attribute, value) in attributes)
      writer.WriteAttributeString(attribute, value);
    writer.WriteEndElement();
  }

  private static void _Layouts(XmlWriter writer, List<(string Width, string Height)> layouts, OpenDocumentDrawingKind kind) {
    var isStarOffice = kind == OpenDocumentDrawingKind.StarOffice;
    for (var i = 0; i < layouts.Count; ++i) {
      writer.WriteStartElement(isStarOffice ? "style:page-master" : "style:page-layout");
      writer.WriteAttributeString("style:name", $"PM{i + 1}");
      _Element(writer, isStarOffice ? "style:properties" : "style:page-layout-properties",
        ("fo:margin-top", "0cm"), ("fo:margin-bottom", "0cm"), ("fo:margin-left", "0cm"), ("fo:margin-right", "0cm"),
        ("fo:page-width", layouts[i].Width), ("fo:page-height", layouts[i].Height));
      writer.WriteEndElement();
    }
  }

  private static void _Masters(XmlWriter writer, int count, OpenDocumentDrawingKind kind) {
    writer.WriteStartElement("office:master-styles");
    for (var i = 0; i < count; ++i)
      _Element(writer, "style:master-page", ("style:name", $"Default{i + 1}"), ("draw:style-name", "dp1"), (kind == OpenDocumentDrawingKind.StarOffice ? "style:page-master-name" : "style:page-layout-name", $"PM{i + 1}"));
    writer.WriteEndElement();
  }

  /// <summary>The style of the pages.</summary>
  private static void _GroundStyle(XmlWriter writer) => _Element(writer, "style:style", ("style:name", "dp1"), ("style:family", "drawing-page"));

  /// <summary>The style of the pages and that of the pictures: nothing behind them and nothing around them.</summary>
  private static void _PageStyles(XmlWriter writer, OpenDocumentDrawingKind kind) {
    var isStarOffice = kind == OpenDocumentDrawingKind.StarOffice;
    _GroundStyle(writer);
    writer.WriteStartElement("style:style");
    writer.WriteAttributeString("style:name", "gr1");
    writer.WriteAttributeString("style:family", isStarOffice ? "graphics" : "graphic");
    _Element(writer, isStarOffice ? "style:properties" : "style:graphic-properties", ("draw:stroke", "none"), ("draw:fill", "none"));
    writer.WriteEndElement();
  }

  private static void _Pages(XmlWriter writer, (string Width, string Height)[] sizes, List<(string Width, string Height)> layouts, OpenDocumentDrawingKind kind, byte[][]? pictures) {
    var isStarOffice = kind == OpenDocumentDrawingKind.StarOffice;
    writer.WriteStartElement("office:body");
    if (!isStarOffice)
      writer.WriteStartElement("office:drawing");
    for (var i = 0; i < sizes.Length; ++i) {
      writer.WriteStartElement("draw:page");
      writer.WriteAttributeString("draw:name", $"page{i + 1}");
      writer.WriteAttributeString("draw:style-name", "dp1");
      writer.WriteAttributeString("draw:master-page-name", $"Default{layouts.IndexOf(sizes[i]) + 1}");

      // StarOffice had no frames; the picture stated its place itself.
      writer.WriteStartElement(isStarOffice ? "draw:image" : "draw:frame");
      writer.WriteAttributeString("draw:style-name", "gr1");
      writer.WriteAttributeString("svg:width", sizes[i].Width);
      writer.WriteAttributeString("svg:height", sizes[i].Height);
      writer.WriteAttributeString("svg:x", "0cm");
      writer.WriteAttributeString("svg:y", "0cm");
      if (!isStarOffice)
        writer.WriteStartElement("draw:image");
      if (pictures != null) {
        writer.WriteStartElement("office:binary-data");
        writer.WriteBase64(pictures[i], 0, pictures[i].Length);
        writer.WriteEndElement();
      } else {
        writer.WriteAttributeString("xlink:href", (isStarOffice ? "#" : "") + _PictureName(i));
        writer.WriteAttributeString("xlink:type", "simple");
        writer.WriteAttributeString("xlink:show", "embed");
        writer.WriteAttributeString("xlink:actuate", "onLoad");
      }

      if (!isStarOffice)
        writer.WriteEndElement();
      writer.WriteEndElement();
      writer.WriteEndElement();
    }

    if (!isStarOffice)
      writer.WriteEndElement();
    writer.WriteEndElement();
  }

  private static void _Meta(XmlWriter writer, IReadOnlyList<TextMetadataEntry> texts, OpenDocumentDrawingKind kind) {
    if (texts.Count == 0)
      return;

    writer.WriteStartElement("office:meta");
    var written = new HashSet<string>(StringComparer.Ordinal);
    foreach (var (keyword, text, _, _, _) in texts) {
      // PNG and JPEG files may carry characters no XML can.
      var value = string.Concat(text.EnumerateRunes().Where(rune => rune.Value is '\t' or '\n' or '\r' or >= ' ' and not (0xFFFE or 0xFFFF)).Select(rune => rune.ToString()));
      var element = OdgNames.MetaElementOf(keyword);
      if (element == null || element == "meta:creation-date" && !DateTime.TryParseExact(value, _DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || !written.Add(element)) {
        var name = keyword == "" ? "Comment" : string.Concat(keyword.Where(character => character >= ' ' && XmlConvert.IsXmlChar(character)));
        if (!written.Add("name " + name))
          continue;

        writer.WriteStartElement("meta:user-defined");
        writer.WriteAttributeString("meta:name", name);
      } else {
        if (element == "meta:keyword" && kind == OpenDocumentDrawingKind.StarOffice)
          writer.WriteStartElement("meta:keywords");
        writer.WriteStartElement(element);
      }

      writer.WriteString(value);
      writer.WriteEndElement();
      if (element == "meta:keyword" && kind == OpenDocumentDrawingKind.StarOffice)
        writer.WriteEndElement();
    }

    writer.WriteEndElement();
  }

  private static readonly string[] _DateFormats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK"];

  private static byte[] _Manifest(List<OdgPart> parts, OpenDocumentDrawingKind kind) {
    var isStarOffice = kind == OpenDocumentDrawingKind.StarOffice;
    using var memory = new MemoryStream();
    using (var writer = _Writer(memory)) {
      writer.WriteStartElement("manifest:manifest");
      writer.WriteAttributeString("xmlns:manifest", isStarOffice ? "http://openoffice.org/2001/manifest" : "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0");
      if (!isStarOffice)
        writer.WriteAttributeString("manifest:version", "1.3");
      _Element(writer, "manifest:file-entry", ("manifest:media-type", OdgNames.TypeOf(kind)), ("manifest:full-path", "/"));
      foreach (var part in parts)
        if (part.Name != OdgNames.MimeTypePart)
          _Element(writer, "manifest:file-entry", ("manifest:media-type", part.Name.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "text/xml"), ("manifest:full-path", part.Name));
      writer.WriteEndElement();
    }

    return memory.ToArray();
  }
}
