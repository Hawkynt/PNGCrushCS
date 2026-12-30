using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>The names the files use: their kinds, their namespaces and the parts of a package.</summary>
internal static class OdgNames {

  public const string DrawingType = "application/vnd.oasis.opendocument.graphics";
  public const string TemplateType = DrawingType + "-template";
  public const string StarOfficeType = "application/vnd.sun.xml.draw";
  public const string StarOfficeTemplateType = StarOfficeType + ".template";

  public const string MimeTypePart = "mimetype";
  public const string ManifestPart = "META-INF/manifest.xml";
  public const string ContentPart = "content.xml";
  public const string StylesPart = "styles.xml";
  public const string MetaPart = "meta.xml";
  public const string ThumbnailPart = "Thumbnails/thumbnail.png";

  private const string _Oasis = "urn:oasis:names:tc:opendocument:xmlns:";
  private const string _StarOffice = "http://openoffice.org/2000/";

  /// <summary>The prefix each namespace is known by here, whatever prefix a file binds it to.</summary>
  /// <remarks>StarOffice had namespaces of its own for the same elements, so both lead to one name.</remarks>
  private static readonly Dictionary<string, string> _Prefixes = new(StringComparer.Ordinal) {
    [_Oasis + "office:1.0"] = "office", [_StarOffice + "office"] = "office",
    [_Oasis + "style:1.0"] = "style", [_StarOffice + "style"] = "style",
    [_Oasis + "text:1.0"] = "text", [_StarOffice + "text"] = "text",
    [_Oasis + "table:1.0"] = "table", [_StarOffice + "table"] = "table",
    [_Oasis + "drawing:1.0"] = "draw", [_StarOffice + "drawing"] = "draw",
    [_Oasis + "presentation:1.0"] = "presentation", [_StarOffice + "presentation"] = "presentation",
    [_Oasis + "dr3d:1.0"] = "dr3d", [_StarOffice + "dr3d"] = "dr3d",
    [_Oasis + "form:1.0"] = "form", [_StarOffice + "form"] = "form",
    [_Oasis + "meta:1.0"] = "meta", [_StarOffice + "meta"] = "meta",
    [_Oasis + "manifest:1.0"] = "manifest", ["http://openoffice.org/2001/manifest"] = "manifest",
    [_Oasis + "xsl-fo-compatible:1.0"] = "fo", ["http://www.w3.org/1999/XSL/Format"] = "fo",
    [_Oasis + "svg-compatible:1.0"] = "svg", ["http://www.w3.org/2000/svg"] = "svg",
    ["http://www.w3.org/1999/xlink"] = "xlink",
    ["http://purl.org/dc/elements/1.1/"] = "dc",
    ["http://openoffice.org/2010/draw"] = "drawooo",
    ["urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0"] = "loext"
  };

  /// <summary>The name of an element or attribute, or null for one of a namespace that is not of interest.</summary>
  public static string? Known(string space, string name) => _Prefixes.TryGetValue(space, out var prefix) ? $"{prefix}:{name}" : null;

  /// <summary>The elements that hold what a document says about itself, and the keywords pictures have for the same.</summary>
  private static readonly (string Element, string Keyword)[] _Meta = [
    ("dc:title", "Title"), ("dc:creator", "Author"), ("dc:description", "Description"), ("dc:subject", "Subject"),
    ("meta:keyword", "Keywords"), ("meta:creation-date", "Creation Time"), ("meta:generator", "Software")
  ];

  public static string? KeywordOf(string element) => Array.Find(_Meta, pair => pair.Element == element).Keyword;

  public static string? MetaElementOf(string keyword) => Array.Find(_Meta, pair => pair.Keyword == keyword).Element;

  /// <summary>Which kind of drawing a media type stands for.</summary>
  public static OpenDocumentDrawingKind KindOf(string mediaType) => mediaType switch {
    DrawingType => OpenDocumentDrawingKind.Drawing,
    TemplateType => OpenDocumentDrawingKind.Template,
    StarOfficeType or StarOfficeTemplateType => OpenDocumentDrawingKind.StarOffice,
    _ => throw new InvalidDataException($"The document is of type '{mediaType}', which is not a drawing.")
  };

  /// <summary>The media type a kind of drawing states.</summary>
  public static string TypeOf(OpenDocumentDrawingKind kind) => kind switch {
    OpenDocumentDrawingKind.Template => TemplateType,
    OpenDocumentDrawingKind.StarOffice => StarOfficeType,
    _ => DrawingType
  };
}
