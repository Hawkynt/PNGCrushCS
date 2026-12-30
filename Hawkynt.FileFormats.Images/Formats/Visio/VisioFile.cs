using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Visio;

/// <summary>A drawing of Microsoft Visio: a stack of pages with shapes, text and pictures on them.</summary>
/// <remarks>
/// <para>
/// Each page is one picture, drawn at 96 dots an inch on a clear ground with the pages it names as its background
/// underneath. Those background pages follow the others. A file with nothing but masters, a stencil, shows these.
/// A page that is nothing but one picture gives that picture back, pixel for pixel. What a page has and is not
/// drawn is told by <see cref="NotDrawn"/>.
/// </para>
/// <para>
/// Pictures are written as PNG, each on a page of its own that has a 96th of an inch for every pixel, into a
/// <c>.vsdx</c> or <c>.vdx</c> file. A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("application/vnd.ms-visio.drawing.main+xml", "application/vnd.ms-visio.drawing", "application/vnd.visio", "application/vnd.ms-visio.viewer")]
[FormatDetectionPriority(99)]
[VerifiedBy(ConformanceOracle.LibreOffice)]
public sealed class VisioFile :
  IImageFormatReader<VisioFile>, IImageToRawImage<VisioFile>,
  IImageFromRawImage<VisioFile>, IImageFormatWriter<VisioFile>,
  IImageInfoReader<VisioFile>, IMultiImageFileFormat<VisioFile> {

  static string IImageFormatMetadata<VisioFile>.PrimaryExtension => ".vsdx";
  static string[] IImageFormatMetadata<VisioFile>.FileExtensions => [".vsdx", ".vsdm", ".vssx", ".vssm", ".vstx", ".vstm", ".vsd", ".vss", ".vst", ".vdx", ".vsx", ".vtx"];
  static FormatCapability IImageFormatMetadata<VisioFile>.Capabilities => FormatCapability.MultiImage;
  static bool? IImageFormatMetadata<VisioFile>.MatchesSignature(ReadOnlySpan<byte> header) => VisioReader.HasSignature(header);
  static VisioFile IImageFormatReader<VisioFile>.FromSpan(ReadOnlySpan<byte> data) => VisioReader.FromSpan(data);
  static byte[] IImageFormatWriter<VisioFile>.ToBytes(VisioFile file) => VisioWriter.ToBytes(file);

  private readonly VisioDocument _document;

  /// <summary>The page drawn last, for asking about it more than once.</summary>
  private (int Index, OdgDocument Document, IReadOnlyCollection<string> NotDrawn)? _last;

  internal VisioFile(VisioKind kind, VisioDocument document, byte[] data) => (this.Kind, this._document, this.Data) = (kind, document, data);

  /// <summary>What kind of file the drawing is.</summary>
  public VisioKind Kind { get; }

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  /// <summary>The width of the first page's picture.</summary>
  public int Width => this._SizeOf(0).Width;

  /// <summary>The height of the first page's picture.</summary>
  public int Height => this._SizeOf(0).Height;

  /// <summary>The titles, names and dates the document has about itself.</summary>
  public IReadOnlyList<TextMetadataEntry> Texts => this._document.Texts;

  /// <summary>The names of the pages, in the order of their pictures.</summary>
  public IReadOnlyList<string> PageNames => [.. this._document.Pictures.Select(page => page.Name)];

  /// <summary>The kinds of things on a page that its picture lacks; none where everything is drawn.</summary>
  /// <param name="index">Which page, counting from nought.</param>
  public IReadOnlyCollection<string> NotDrawn(int index = 0) => this._Draw(index).NotDrawn;

  /// <summary>The page as the drawing the renderer takes.</summary>
  internal (OdgDocument Document, IReadOnlyCollection<string> NotDrawn) Page(int index) {
    if ((uint)index >= (uint)this._document.Pictures.Count)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The drawing has {this._document.Pictures.Count} pages.");

    lock (this._document) {
      if (this._last is not { } last || last.Index != index) {
        var (document, notDrawn) = VisioDrawing.Of(this._document, this._document.Pictures[index]);
        this._last = last = (index, document, notDrawn);
      }

      return (last.Document, last.NotDrawn);
    }
  }

  private (int Width, int Height) _SizeOf(int index) {
    var document = this.Page(index).Document;
    return OdgRenderer.WholePicture(document, 0) is { } whole ? (whole.Width, whole.Height) : document.SizeOf(document.Pages[0]);
  }

  private (RawImage Picture, IReadOnlyCollection<string> NotDrawn) _Draw(int index) {
    var (document, notDrawn) = this.Page(index);
    if (OdgRenderer.WholePicture(document, 0) is { } whole)
      return (whole, notDrawn);

    var (picture, alsoNotDrawn, hasContent) = OdgRenderer.Render(document, 0);
    var all = new SortedSet<string>(notDrawn, StringComparer.Ordinal);
    all.UnionWith(alsoNotDrawn);

    // An empty picture would pass for an empty page.
    return hasContent || all.Count == 0 ? (picture, all) : throw new NotSupportedException($"Nothing on page {index + 1} of the drawing can be drawn: {string.Join("; ", all)}.");
  }

  public static int ImageCount(VisioFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._document.Pictures.Count;
  }

  public static RawImage ToRawImage(VisioFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(VisioFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var picture = file._Draw(index).Picture;

    // What the picture says about itself goes before what the document says.
    var own = picture.Metadata ?? new();
    var texts = file.Texts.Where(text => own.TextEntries.All(entry => entry.Keyword != text.Keyword)).ToArray();
    return texts.Length == 0 ? picture : new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = picture.Format,
      PixelData = picture.PixelData,
      Palette = picture.Palette,
      PaletteCount = picture.PaletteCount,
      AlphaTable = picture.AlphaTable,
      Metadata = new() {
        Exif = own.Exif,
        XmpPacket = own.XmpPacket,
        Iptc = own.Iptc,
        IccProfile = own.IccProfile,
        IccProfileName = own.IccProfileName,
        DpiX = own.DpiX,
        DpiY = own.DpiY,
        TextEntries = [.. own.TextEntries, .. texts]
      }
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = VisioReader.FromSpan(header);
      var document = file.Page(0).Document;
      var whole = OdgRenderer.WholePicture(document, 0);
      var (width, height) = whole == null ? document.SizeOf(document.Pages[0]) : (whole.Width, whole.Height);
      var format = whole?.Format ?? PixelFormat.Rgba32;
      return new(width, height, RawImage.BitsPerPixel(format), format.ToString(), file.Kind switch { VisioKind.Package => "Deflate", VisioKind.Binary => "LZ", _ => "none" }, ImageCount(file));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  static VisioFile IImageFromRawImage<VisioFile>.FromRawImage(RawImage image, string extension) => FromRawImage(image, extension);

  /// <summary>Makes a drawing (<c>.vsdx</c>) of one page that is the picture.</summary>
  public static VisioFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a drawing of one page that is the picture, of the kind a file extension names.</summary>
  /// <exception cref="NotSupportedException">The extension is one of the binary files or of a stencil, a template or a file with macros.</exception>
  public static VisioFile FromRawImage(RawImage image, string extension) {
    ArgumentException.ThrowIfNullOrWhiteSpace(extension);
    return FromRawImages([image], extension.ToLowerInvariant() switch {
      ".vsdx" => VisioKind.Package,
      ".vdx" => VisioKind.Xml,
      _ => throw new NotSupportedException($"Drawings are written as .vsdx or .vdx, not as '{extension}'.")
    });
  }

  /// <summary>Makes a drawing with a page for every picture.</summary>
  /// <remarks>What the first picture says about itself in words is also what the document does.</remarks>
  /// <exception cref="NotSupportedException"><paramref name="kind"/> is <see cref="VisioKind.Binary"/>.</exception>
  public static VisioFile FromRawImages(IReadOnlyList<RawImage> images, VisioKind kind = VisioKind.Package) {
    ArgumentNullException.ThrowIfNull(images);
    if (kind == VisioKind.Binary)
      throw new NotSupportedException("Binary Visio files are read only.");
    if (images.Count == 0)
      throw new ArgumentException("A drawing has at least one page.", nameof(images));

    foreach (var image in images) {
      ArgumentNullException.ThrowIfNull(image, nameof(images));
      if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
        throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(images));
    }

    return VisioReader.FromBytes(VisioWriter.Assemble(images, kind));
  }
}
