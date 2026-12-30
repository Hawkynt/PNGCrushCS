using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Procreate;

/// <summary>A painting of Procreate for the iPad (<c>.procreate</c>): a canvas with layers, groups and masks.</summary>
/// <remarks>
/// <para>
/// The picture is the flattened one the application keeps in the document. <see cref="Flatten"/> lays the layers over
/// each other anew, which is also what happens where a document lacks it.
/// </para>
/// <para>
/// A picture is written as a document of one layer. Colours are kept premultiplied with their opacity in 8 bits, so
/// that opaque pictures come back exactly and others as far as this allows. A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("application/x-procreate")]
[VerifiedBy(ConformanceOracle.None)] // Written files were taken apart with plistlib, liblzo2 and Pillow; Procreate itself has read none.
public sealed class ProcreateFile :
  IImageFormatReader<ProcreateFile>, IImageToRawImage<ProcreateFile>,
  IImageFromRawImage<ProcreateFile>, IImageFormatWriter<ProcreateFile>, IImageInfoReader<ProcreateFile> {

  internal const string TitleKey = "Title";
  internal const string AuthorKey = "Author";

  static string IImageFormatMetadata<ProcreateFile>.PrimaryExtension => ".procreate";
  static string[] IImageFormatMetadata<ProcreateFile>.FileExtensions => [".procreate"];
  static bool? IImageFormatMetadata<ProcreateFile>.MatchesSignature(ReadOnlySpan<byte> header) => ProcreateReader.HasSignature(header) ? true : null;
  static ProcreateFile IImageFormatReader<ProcreateFile>.FromSpan(ReadOnlySpan<byte> data) => ProcreateReader.FromSpan(data);
  static byte[] IImageFormatWriter<ProcreateFile>.ToBytes(ProcreateFile file) => ProcreateWriter.ToBytes(file);

  private readonly ProcreateDocument _document;

  internal ProcreateFile(byte[] data, ProcreateDocument document) => (this.Data, this._document) = (data, document);

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  /// <summary>The width of the picture as it is looked at.</summary>
  public int Width => ProcreateCompositor.IsTurned(this._document) ? this._document.CanvasHeight : this._document.CanvasWidth;

  /// <summary>The height of the picture as it is looked at.</summary>
  public int Height => ProcreateCompositor.IsTurned(this._document) ? this._document.CanvasWidth : this._document.CanvasHeight;

  /// <summary>How the canvas is turned for that.</summary>
  public ProcreateOrientation Orientation => this._document.Orientation;

  /// <summary>Whether the canvas is mirrored left to right before it is turned.</summary>
  public bool IsFlippedHorizontally => this._document.IsFlippedHorizontally;

  /// <summary>Whether the canvas is mirrored top to bottom before it is turned.</summary>
  public bool IsFlippedVertically => this._document.IsFlippedVertically;

  /// <summary>The edge of the squares the layers are stored in.</summary>
  public int TileSize => this._document.TileSize;

  /// <summary>The name of the document, if it has one.</summary>
  public string? Name => this._document.Name;

  /// <summary>Who signed the document, if anybody did.</summary>
  public string? Author => this._document.Author;

  /// <summary>The resolution in dots an inch.</summary>
  public double? Dpi => this._document.Dpi;

  /// <summary>Whether the canvas is clear below its layers.</summary>
  public bool IsBackgroundHidden => this._document.IsBackgroundHidden;

  /// <summary>Red, green, blue and opacity of the canvas below its layers, from 0 to 1.</summary>
  public IReadOnlyList<float> BackgroundColor => this._document.BackgroundColor;

  /// <summary>The layers and groups, the topmost first.</summary>
  public IReadOnlyList<ProcreateLayer> Layers => this._document.Layers;

  /// <summary>The small picture for lists of documents, or null.</summary>
  public RawImage? Thumbnail {
    get {
      using var package = new ProcreatePackage(this.Data);
      return package.ReadThumbnail() is { } data ? PngFile.ToRawImage(PngReader.FromBytes(data)) : null;
    }
  }

  /// <summary>Lays the layers over each other, whether or not the document has the result already.</summary>
  /// <exception cref="NotSupportedException">A layer has a blend mode that is not known.</exception>
  public RawImage Flatten() {
    using var package = new ProcreatePackage(this.Data);
    return this._Picture(new ProcreateCompositor(this._document, package).Flatten(this._document.Layers));
  }

  /// <summary>Draws one layer alone, without its opacity, mask and blend mode. A group is laid together on a clear ground first.</summary>
  public RawImage Draw(ProcreateLayer layer) {
    ArgumentNullException.ThrowIfNull(layer);
    using var package = new ProcreatePackage(this.Data);
    if (!layer.IsGroup)
      return this._Picture(new ProcreateCompositor(this._document, package).Draw(layer));

    return this._Picture(new ProcreateCompositor(this._document.OnClearGround(), package).Flatten(layer.Children));
  }

  public static RawImage ToRawImage(ProcreateFile file) {
    ArgumentNullException.ThrowIfNull(file);
    using var package = new ProcreatePackage(file.Data);
    var compositor = new ProcreateCompositor(file._document, package);

    // A flattened picture without a single tile is a clear canvas, or one that was never made.
    return file._Picture(package.TilesOf(file._document.Composite).Count > 0 ? compositor.Draw(file._document.Composite!) : compositor.Flatten(file._document.Layers));
  }

  private RawImage _Picture(byte[] pixels) {
    var texts = new List<TextMetadataEntry>();
    if (!string.IsNullOrEmpty(this.Name))
      texts.Add(new(TitleKey, this.Name));
    if (!string.IsNullOrEmpty(this.Author))
      texts.Add(new(AuthorKey, this.Author));
    return new() {
      Width = this.Width,
      Height = this.Height,
      Format = PixelFormat.Rgba32,
      PixelData = pixels,
      Metadata = new() {
        DpiX = this.Dpi,
        DpiY = this.Dpi,
        IccProfile = this._document.ColorProfile,
        IccProfileName = this._document.ColorProfile == null ? null : this._document.ColorProfileName,
        TextEntries = texts
      }
    };
  }

  /// <summary>Tells of the picture without unpacking it. The list of a package is at its end, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ProcreateReader.FromSpan(header);
      using var package = new ProcreatePackage(file.Data);
      var compression = package.CompressionOf(file._document.Composite) ?? _All(file.Layers).Select(package.CompressionOf).FirstOrDefault(static name => name != null) ?? "none";
      return new(file.Width, file.Height, 32, nameof(PixelFormat.Rgba32), compression, 1);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static IEnumerable<ProcreateLayer> _All(IEnumerable<ProcreateLayer> layers) => layers.SelectMany(static layer => _All(layer.Children).Prepend(layer));

  /// <summary>Makes a document of one layer that is the picture.</summary>
  public static ProcreateFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(image));
    if ((long)image.Width * image.Height > ProcreateDocument.MaximumPixels)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is too large for a canvas.", nameof(image));

    return ProcreateReader.FromBytes(ProcreateWriter.Assemble(image));
  }
}
