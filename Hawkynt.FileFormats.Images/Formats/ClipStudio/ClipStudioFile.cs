using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.ClipStudio;

/// <summary>A document of CLIP STUDIO PAINT (<c>.clip</c>): a canvas with layers, folders, masks and corrections.</summary>
/// <remarks>
/// <para>
/// The picture is the one the application keeps in the document. Of a large canvas that is only a smaller copy; then the
/// layers are laid over each other anew in full size, as <see cref="Flatten"/> does, unless <see cref="UndrawnLayers"/>
/// says that something would be missing.
/// </para>
/// <para>
/// A picture is written as a document of one layer, without a paper below it, so that every pixel that can be seen comes back
/// exactly. A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("application/x-clip-studio-paint")]
[FormatMagicBytes([0x43, 0x53, 0x46, 0x43, 0x48, 0x55, 0x4E, 0x4B])] // CSFCHUNK
[VerifiedBy(ConformanceOracle.None)] // Written files were read by SQLite and clipparse; the application itself has read none.
public sealed class ClipStudioFile :
  IImageFormatReader<ClipStudioFile>, IImageToRawImage<ClipStudioFile>,
  IImageFromRawImage<ClipStudioFile>, IImageFormatWriter<ClipStudioFile>, IImageInfoReader<ClipStudioFile> {

  static string IImageFormatMetadata<ClipStudioFile>.PrimaryExtension => ".clip";
  static string[] IImageFormatMetadata<ClipStudioFile>.FileExtensions => [".clip", ".lip"];
  static ClipStudioFile IImageFormatReader<ClipStudioFile>.FromSpan(ReadOnlySpan<byte> data) => ClipStudioReader.FromSpan(data);
  static byte[] IImageFormatWriter<ClipStudioFile>.ToBytes(ClipStudioFile file) => ClipStudioWriter.ToBytes(file);

  /// <summary>Above this many pixels in all layers there has to be a fitting number of bytes.</summary>
  private const long _PlausibleWork = 1L << 32;

  private const int _WorkPerByte = 16384;

  private readonly ClipStudioDocument _document;
  private readonly (int Width, int Height)? _previewSize;

  internal ClipStudioFile(byte[] data, ClipStudioDocument document) {
    (this.Data, this._document) = (data, document);
    this._previewSize = _SizeOf(document.Preview);
    List<ClipStudioLayer> undrawn = [];
    _FindUndrawn(document.Layers, undrawn);
    this.UndrawnLayers = undrawn;
  }

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  /// <summary>The width of the canvas.</summary>
  public int CanvasWidth => this._document.Width;

  /// <summary>The height of the canvas.</summary>
  public int CanvasHeight => this._document.Height;

  /// <summary>The width of the picture, which is smaller than the canvas where only the small copy shows everything.</summary>
  public int Width => this._UsesPreview ? this._previewSize!.Value.Width : this.CanvasWidth;

  /// <summary>The height of the picture, as with <see cref="Width"/>.</summary>
  public int Height => this._UsesPreview ? this._previewSize!.Value.Height : this.CanvasHeight;

  /// <summary>The resolution in dots an inch.</summary>
  public double Dpi => this._document.Dpi;

  /// <summary>The layers and folders, the lowest first.</summary>
  public IReadOnlyList<ClipStudioLayer> Layers => this._document.Layers;

  /// <summary>
  /// The visible layers that <see cref="Flatten"/> leaves out or draws in part: lines and models of which only the settings
  /// are stored, text in balloons, comic frames, animations, and effects other than the border.
  /// </summary>
  public IReadOnlyList<ClipStudioLayer> UndrawnLayers { get; }

  /// <summary>The picture of the whole canvas that the application keeps in the document, or null. It is often smaller than the canvas.</summary>
  public RawImage? Preview => this._previewSize == null ? null : PngFile.ToRawImage(PngReader.FromBytes(this._document.Preview!));

  private bool _UsesPreview => this._previewSize is { } size && (size == (this.CanvasWidth, this.CanvasHeight) || this.UndrawnLayers.Count > 0);

  /// <summary>Lays the layers over each other in the size of the canvas, whether or not the document has the result already.</summary>
  /// <exception cref="InvalidDataException">The layers share their pixels to a degree no real document has, or their data is damaged.</exception>
  public RawImage Flatten() {
    // Rows of a database are cheap, so a small file could keep a computer busy for hours.
    var work = _Count(this.Layers) * this.CanvasWidth * this.CanvasHeight;
    if (work > _PlausibleWork && work / _WorkPerByte > this.Data.Length)
      throw new InvalidDataException($"{_Count(this.Layers)} layers of {this.CanvasWidth} by {this.CanvasHeight} pixels do not come in {this.Data.Length} bytes.");

    return this._Picture(this.CanvasWidth, this.CanvasHeight, new ClipStudioCompositor(this._document).Flatten(this.Layers));
  }

  private static long _Count(IReadOnlyList<ClipStudioLayer> layers) => layers.Sum(static l => 1 + _Count(l.Children));

  /// <summary>Draws one layer alone, without its opacity, mask and blend mode. Corrections have nothing to change then and give a clear picture.</summary>
  public RawImage Draw(ClipStudioLayer layer) {
    ArgumentNullException.ThrowIfNull(layer);
    return this._Picture(this.CanvasWidth, this.CanvasHeight, new ClipStudioCompositor(this._document).Draw(layer));
  }

  public static RawImage ToRawImage(ClipStudioFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._UsesPreview && file.Preview is { } preview ? file._Picture(preview.Width, preview.Height, preview.ToRgba32()) : file.Flatten();
  }

  private RawImage _Picture(int width, int height, byte[] pixels) {
    // A smaller copy covers the same paper with fewer dots.
    var dpi = this.Dpi * width / this.CanvasWidth;
    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Rgba32,
      PixelData = pixels,
      Metadata = double.IsFinite(dpi) && dpi > 0 ? new() { DpiX = dpi, DpiY = dpi } : null
    };
  }

  private static (int, int)? _SizeOf(byte[]? png) {
    if (png is not { Length: >= 24 } || !png.AsSpan(1).StartsWith("PNG"u8))
      return null;

    var (width, height) = (BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
    return ClipStudioDocument.IsPlausible(width, height, png.Length) ? ((int)width, (int)height) : null;
  }

  private static void _FindUndrawn(IReadOnlyList<ClipStudioLayer> layers, List<ClipStudioLayer> result) {
    foreach (var layer in layers.Where(static l => l is { IsVisible: true, Opacity: > 0 })) {
      if (!layer.IsDrawable)
        result.Add(layer);
      _FindUndrawn(layer.Children, result);
    }
  }

  /// <summary>Tells of the picture without unpacking it. What a document is made of stands at its end, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ClipStudioReader.FromSpan(header);
      return new(file.Width, file.Height, 32, nameof(PixelFormat.Rgba32), "Deflate", 1);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Makes a document of one layer that is the picture.</summary>
  public static ClipStudioFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(image));
    if ((long)image.Width * image.Height > ClipStudioDocument.MaximumPixels)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is too large for a canvas.", nameof(image));

    return ClipStudioReader.FromBytes(ClipStudioWriter.Assemble(image));
  }
}
