using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>A drawing of LibreOffice, OpenOffice or StarOffice: a stack of pages with shapes, text and pictures on them.</summary>
/// <remarks>
/// <para>
/// Each page is one picture, drawn at 96 dots an inch on a clear ground. A page that is nothing but one
/// picture gives that picture back, pixel for pixel. What a page has and is not drawn is told by
/// <see cref="NotDrawn"/>.
/// </para>
/// <para>
/// Pictures are written as PNG, each on a page of its own that has a 96th of an inch for every pixel.
/// A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType(OdgNames.DrawingType, OdgNames.TemplateType, OdgNames.StarOfficeType, OdgNames.StarOfficeTemplateType)]
[VerifiedBy(ConformanceOracle.LibreOffice)]
public sealed class OpenDocumentDrawingFile :
  IImageFormatReader<OpenDocumentDrawingFile>, IImageToRawImage<OpenDocumentDrawingFile>,
  IImageFromRawImage<OpenDocumentDrawingFile>, IImageFormatWriter<OpenDocumentDrawingFile>,
  IImageInfoReader<OpenDocumentDrawingFile>, IMultiImageFileFormat<OpenDocumentDrawingFile> {

  static string IImageFormatMetadata<OpenDocumentDrawingFile>.PrimaryExtension => ".odg";
  static string[] IImageFormatMetadata<OpenDocumentDrawingFile>.FileExtensions => [".odg", ".otg", ".fodg", ".sxd", ".std"];
  static FormatCapability IImageFormatMetadata<OpenDocumentDrawingFile>.Capabilities => FormatCapability.MultiImage;
  static bool? IImageFormatMetadata<OpenDocumentDrawingFile>.MatchesSignature(ReadOnlySpan<byte> header) => OpenDocumentDrawingReader.HasSignature(header) ? true : null;
  static OpenDocumentDrawingFile IImageFormatReader<OpenDocumentDrawingFile>.FromSpan(ReadOnlySpan<byte> data) => OpenDocumentDrawingReader.FromSpan(data);
  static byte[] IImageFormatWriter<OpenDocumentDrawingFile>.ToBytes(OpenDocumentDrawingFile file) => OpenDocumentDrawingWriter.ToBytes(file);

  private readonly OdgDocument _document;

  internal OpenDocumentDrawingFile(OpenDocumentDrawingKind kind, OdgDocument document, byte[] data)
    => (this.Kind, this._document, this.Data) = (kind, document, data);

  /// <summary>How the drawing is packed.</summary>
  public OpenDocumentDrawingKind Kind { get; }

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  /// <summary>The width of the first page's picture.</summary>
  public int Width => this._SizeOf(0).Width;

  /// <summary>The height of the first page's picture.</summary>
  public int Height => this._SizeOf(0).Height;

  /// <summary>The titles, names and dates the document has about itself.</summary>
  public IReadOnlyList<TextMetadataEntry> Texts => this._document.Texts;

  /// <summary>The small preview the document brings along, or null.</summary>
  public RawImage? Thumbnail => this._document.Thumbnail is { } data ? OdgPicture.Read(data) : null;

  private (int Width, int Height) _SizeOf(int index) {
    lock (this._document)
      return OdgRenderer.WholePicture(this._document, index) is { } whole ? (whole.Width, whole.Height) : this._document.SizeOf(this._document.Pages[index]);
  }

  /// <summary>The kinds of things on a page that its picture lacks; none where everything is drawn.</summary>
  /// <param name="index">Which page, counting from nought.</param>
  public IReadOnlyCollection<string> NotDrawn(int index = 0) => this._Draw(index).NotDrawn;

  private (RawImage Picture, IReadOnlyCollection<string> NotDrawn) _Draw(int index) {
    if ((uint)index >= (uint)this._document.Pages.Count)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The drawing has {this._document.Pages.Count} pages.");

    lock (this._document) {
      if (OdgRenderer.WholePicture(this._document, index) is { } whole)
        return (whole, []);

      var (picture, notDrawn, hasContent) = OdgRenderer.Render(this._document, index);
      if (hasContent || notDrawn.Count == 0)
        return (picture, notDrawn);

      // An empty picture would pass for an empty page.
      if (index == 0 && this.Thumbnail is { } thumbnail)
        return (OdgRenderer.Preview(this._document, thumbnail), [.. notDrawn, "the page itself, whose small preview is shown enlarged"]);
      throw new NotSupportedException($"Nothing on page {index + 1} of the drawing can be drawn: {string.Join("; ", notDrawn)}.");
    }
  }

  public static int ImageCount(OpenDocumentDrawingFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._document.Pages.Count;
  }

  public static RawImage ToRawImage(OpenDocumentDrawingFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(OpenDocumentDrawingFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var picture = file._Draw(index).Picture;

    // What the picture says about itself goes before what the document says.
    var own = picture.Metadata ?? new();
    var texts = file.Texts.Where(text => own.TextEntries.All(entry => entry.Keyword != text.Keyword && entry.Text != text.Text)).ToArray();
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
      var file = OpenDocumentDrawingReader.FromSpan(header);
      var whole = OdgRenderer.WholePicture(file._document, 0);
      var (width, height) = whole == null ? file._document.SizeOf(file._document.Pages[0]) : (whole.Width, whole.Height);
      var format = whole?.Format ?? PixelFormat.Rgba32;
      return new(width, height, RawImage.BitsPerPixel(format), format.ToString(), file.Kind == OpenDocumentDrawingKind.Flat ? "none" : "Deflate", file._document.Pages.Count);
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  static OpenDocumentDrawingFile IImageFromRawImage<OpenDocumentDrawingFile>.FromRawImage(RawImage image, string extension) => FromRawImage(image, extension);

  /// <summary>Makes a drawing (<c>.odg</c>) of one page that is the picture.</summary>
  public static OpenDocumentDrawingFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a drawing of one page that is the picture, of the kind a file extension names.</summary>
  public static OpenDocumentDrawingFile FromRawImage(RawImage image, string extension) {
    ArgumentException.ThrowIfNullOrWhiteSpace(extension);
    return FromRawImages([image], extension.ToLowerInvariant() switch {
      ".odg" => OpenDocumentDrawingKind.Drawing,
      ".otg" => OpenDocumentDrawingKind.Template,
      ".fodg" => OpenDocumentDrawingKind.Flat,
      ".sxd" or ".std" => OpenDocumentDrawingKind.StarOffice,
      _ => throw new ArgumentException($"No kind of drawing has the extension '{extension}'.", nameof(extension))
    });
  }

  /// <summary>Makes a drawing with a page for every picture.</summary>
  /// <remarks>
  /// What the first picture says about itself in words is also what the document does. Each page has the
  /// size of its picture; LibreOffice Draw gives all pages the size of the first one.
  /// </remarks>
  public static OpenDocumentDrawingFile FromRawImages(IReadOnlyList<RawImage> images, OpenDocumentDrawingKind kind = OpenDocumentDrawingKind.Drawing) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("A drawing has at least one page.", nameof(images));

    foreach (var image in images) {
      ArgumentNullException.ThrowIfNull(image, nameof(images));
      if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
        throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(images));
    }

    return OpenDocumentDrawingReader.FromBytes(OpenDocumentDrawingWriter.Assemble(images, kind));
  }
}
