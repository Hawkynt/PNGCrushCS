using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>A drawing taken in: its pages, its styles and the pictures it brings along.</summary>
internal sealed class OdgDocument {

  private readonly Dictionary<string, byte[]> _parts = new(StringComparer.Ordinal);
  private readonly OdgStyles _common = new();
  private readonly List<OdgNode> _pages = [];
  private readonly Dictionary<string, OdgNode> _masters = new(StringComparer.Ordinal);
  private readonly HashSet<string> _hiddenLayers = new(StringComparer.Ordinal);
  private OdgNode? _firstMaster;

  /// <summary>The styles as the pages see them.</summary>
  public OdgStyles PageStyles { get; }

  /// <summary>The styles as the master pages see them.</summary>
  public OdgStyles MasterStyles { get; }

  public IReadOnlyList<OdgNode> Pages => this._pages;

  /// <summary>Titles, names and the like, under the names of <see cref="TextMetadataEntry"/>.</summary>
  public IReadOnlyList<TextMetadataEntry> Texts { get; }

  /// <summary>What an angle of a gradient counts that has no unit, in radians.</summary>
  /// <remarks>
  /// The standard means degrees. Every program wrote tenths of them until LibreOffice 7, and no
  /// version of the standard before 1.2 is known to have been written otherwise.
  /// </remarks>
  public double BareAngle { get; }

  /// <summary>Whether a relative step after a closed figure counts from that figure's last point instead of its first.</summary>
  public bool StaysAfterClosing { get; }

  /// <summary>Reads the parts of a package.</summary>
  public OdgDocument(IReadOnlyList<OdgPart> parts) {
    foreach (var part in parts)
      this._parts.TryAdd(part.Name, part.Data);

    if (this._parts.TryGetValue(OdgNames.ManifestPart, out var manifest) && OdgNode.Read(manifest, OdgNames.ManifestPart).Find("manifest:encryption-data") != null)
      throw new NotSupportedException("The drawing is encrypted, and its password is not known.");

    var content = this._Tree(OdgNames.ContentPart) ?? throw new InvalidDataException("The package has no content.xml, so there is no drawing in it.");
    var styles = this._Tree(OdgNames.StylesPart);
    var meta = this._Tree(OdgNames.MetaPart);

    (this.PageStyles, this.MasterStyles) = (new(this._common), new(this._common));
    this._AddFonts(styles);
    this._AddFonts(content);
    this._common.Add(styles?.Child("office:styles"));
    this._common.Add(content.Child("office:styles"));
    this.PageStyles.Add(content.Child("office:automatic-styles"));
    this.MasterStyles.Add(styles?.Child("office:automatic-styles"));
    this._AddMasters(styles?.Child("office:master-styles"));
    this._AddPages(content);
    (this.BareAngle, this.StaysAfterClosing) = _Habits(content, meta);
    this.Texts = _TextsOf(meta);
  }

  /// <summary>Reads a drawing that is one XML file.</summary>
  /// <param name="document">The file.</param>
  /// <param name="parts">What the drawing refers to and the file does not hold itself, or null.</param>
  public OdgDocument(OdgNode document, IReadOnlyDictionary<string, byte[]>? parts = null) {
    foreach (var (name, data) in parts ?? new Dictionary<string, byte[]>())
      this._parts[name] = data;

    this.PageStyles = this.MasterStyles = new(this._common);
    this._AddFonts(document);
    this._common.Add(document.Child("office:styles"));
    this.PageStyles.Add(document.Child("office:automatic-styles"));
    this._AddMasters(document.Child("office:master-styles"));
    this._AddPages(document);
    (this.BareAngle, this.StaysAfterClosing) = _Habits(document, document);
    this.Texts = _TextsOf(document);
  }

  private void _AddFonts(OdgNode? document) => this._common.Add(document?.Child("office:font-face-decls") ?? document?.Child("office:font-decls"));

  private OdgNode? _Tree(string part) => this._parts.TryGetValue(part, out var data) ? OdgNode.Read(data, part) : null;

  private void _AddMasters(OdgNode? container) {
    foreach (var element in container?.Children ?? [])
      switch (element.Name) {
        case "style:master-page":
          this._firstMaster ??= element;
          this._masters.TryAdd(element["style:name"] ?? "", element);
          break;
        case "draw:layer-set":
          foreach (var layer in element.Children)
            if (layer["draw:display"] is "none" or "screen")
              this._hiddenLayers.Add(layer["draw:name"] ?? "");
          break;
      }
  }

  private void _AddPages(OdgNode document) {
    var body = document.Child("office:body") ?? throw new InvalidDataException("The document has no body.");
    if (document["office:class"] is { } kind and not "drawing")
      throw new InvalidDataException($"The document is of class '{kind}', which is not a drawing.");

    // StarOffice puts the pages into the body itself.
    foreach (var child in (body.Child("office:drawing") ?? body).Children)
      if (child.Name == "draw:page")
        this._pages.Add(child);

    if (this._pages.Count == 0)
      throw new InvalidDataException("The document has no pages to draw.");
  }

  /// <summary>Tells from what the file says about itself which of two readings of a value is meant.</summary>
  private static (double BareAngle, bool StaysAfterClosing) _Habits(OdgNode content, OdgNode? meta) {
    var generator = meta?.Find("meta:generator")?.AllText() ?? "";
    var libreOffice = _VersionOf(generator, "LibreOffice/") ?? _VersionOf(generator, "LibreOfficeDev/");
    var openOffice = _VersionOf(generator, "OpenOffice.org/") ?? _VersionOf(generator, "OpenOffice/") ?? (generator.Contains("OpenOffice", StringComparison.Ordinal) || generator.Contains("StarOffice", StringComparison.Ordinal) ? 0 : null);
    var version = OdgUnits.Number(content["office:version"]) ?? 0;
    var isTenths = version < 1.2 || version == 1.2 && (libreOffice < 7 || openOffice != null);
    return (Math.PI / (isTenths ? 1800 : 180), libreOffice < 3.5 || openOffice < 4.1);
  }

  private static double? _VersionOf(string generator, string name) {
    var at = generator.IndexOf(name, StringComparison.Ordinal);
    if (at < 0)
      return null;

    var numbers = generator[(at + name.Length)..].Split('.', '$', ' ');
    return numbers.Length > 1 && int.TryParse(numbers[0], out var major) && int.TryParse(numbers[1], out var minor) ? major + Math.Min(minor, 9) / 10.0 : null;
  }

  private static IReadOnlyList<TextMetadataEntry> _TextsOf(OdgNode? meta) {
    var texts = new List<TextMetadataEntry>();
    foreach (var element in meta?.Find("office:meta")?.Children ?? [])
      foreach (var stated in element.Name == "meta:keywords" ? element.Children : [element]) {
        var keyword = stated.Name == "meta:user-defined" ? stated["meta:name"] : OdgNames.KeywordOf(stated.Name);
        if (keyword is not { Length: > 0 } || stated.AllText() is not { Length: > 0 } text)
          continue;

        // Each keyword has an element of its own.
        var known = stated.Name == "meta:keyword" ? texts.FindIndex(entry => entry.Keyword == keyword) : -1;
        if (known >= 0)
          texts[known] = new(keyword, $"{texts[known].Text}, {text}");
        else
          texts.Add(new(keyword, text));
      }

    return texts;
  }

  public bool IsHidden(string? layer) => layer != null && this._hiddenLayers.Contains(layer);

  /// <summary>The master a page is based on.</summary>
  public OdgNode? MasterOf(OdgNode page) => this._masters.GetValueOrDefault(page["draw:master-page-name"] ?? "") ?? this._firstMaster;

  /// <summary>The size of a page and its margins, in hundredths of a millimetre.</summary>
  public (double Width, double Height, double Left, double Top, double Right, double Bottom) LayoutOf(OdgNode page) {
    var master = this.MasterOf(page);
    var layout = this.MasterStyles.Find("style:page-layout", master?["style:page-layout-name"] ?? master?["style:page-master-name"]);
    var properties = layout?.Child("style:page-layout-properties") ?? layout?.Child("style:properties");
    var all = properties?["fo:margin"];

    // A4, where the file does not say.
    var width = OdgUnits.Length(properties?["fo:page-width"], 21000);
    var height = OdgUnits.Length(properties?["fo:page-height"], 29700);
    if (width <= 0 || height <= 0)
      throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A page of {width / 1000} by {height / 1000} cm has no room for a drawing."));

    return (width, height, Margin("left"), Margin("top"), Margin("right"), Margin("bottom"));

    double Margin(string side) => OdgUnits.Length(properties?["fo:margin-" + side] ?? all, 0);
  }

  /// <summary>The size a page is drawn at.</summary>
  public (int Width, int Height) SizeOf(OdgNode page) {
    var (width, height, _, _, _, _) = this.LayoutOf(page);
    return VectorViewport.Cap(width / OdgUnits.PerPixel, height / OdgUnits.PerPixel);
  }

  /// <summary>The bytes of a picture an element refers to or holds, or null where they are not in the file.</summary>
  public byte[]? DataOf(OdgNode element) {
    if (element.Child("office:binary-data") is { } binary)
      try {
        return Convert.FromBase64String(binary.AllText());
      } catch (FormatException failure) {
        throw new InvalidDataException("A picture in the drawing is not valid base64.", failure);
      }

    // StarOffice marks a part of the package with a number sign.
    var name = element["xlink:href"]?.TrimStart('#') ?? "";
    return this._parts.GetValueOrDefault(name.StartsWith("./", StringComparison.Ordinal) ? name[2..] : name);
  }

  /// <summary>The small preview the file brings along, or null.</summary>
  public byte[]? Thumbnail => this._parts.GetValueOrDefault(OdgNames.ThumbnailPart);
}
