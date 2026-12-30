using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Sai;

/// <summary>A document of PaintTool SAI 1 (<c>.sai</c>): a canvas with layers, sets of layers and masks.</summary>
/// <remarks>
/// <para>
/// The document keeps only a small copy of its picture, so the layers are laid over each other. Laid over white the
/// result is what the application shows. A document with a layer that cannot be drawn is refused, with the name of the
/// layer; <see cref="Flatten"/> draws all the others.
/// </para>
/// <para>
/// A picture is written as a document of one layer. Colours are kept premultiplied with their opacity in 14 bits, so
/// that every pixel with an opacity of 5 or more comes back exactly. A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("application/x-sai")]
[VerifiedBy(ConformanceOracle.None)] // Real documents, taken apart and written anew, come out byte for byte; the application itself has read no written one.
public sealed class SaiFile :
  IImageFormatReader<SaiFile>, IImageToRawImage<SaiFile>,
  IImageFromRawImage<SaiFile>, IImageFormatWriter<SaiFile>, IImageInfoReader<SaiFile> {

  static string IImageFormatMetadata<SaiFile>.PrimaryExtension => ".sai";
  static string[] IImageFormatMetadata<SaiFile>.FileExtensions => [".sai"];
  static bool? IImageFormatMetadata<SaiFile>.MatchesSignature(ReadOnlySpan<byte> header) => SaiVolume.HasSignature(header) ? true : null;
  static SaiFile IImageFormatReader<SaiFile>.FromSpan(ReadOnlySpan<byte> data) => SaiReader.FromSpan(data);
  static byte[] IImageFormatWriter<SaiFile>.ToBytes(SaiFile file) => SaiWriter.ToBytes(file);

  private readonly SaiVolume _volume;
  private readonly SaiDocument _document;

  internal SaiFile(byte[] data, SaiVolume volume, SaiDocument document) => (this.Data, this._volume, this._document) = (data, volume, document);

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  public int Width => this._document.Width;
  public int Height => this._document.Height;

  /// <summary>The resolution in dots an inch.</summary>
  public double? Dpi => this._document.Dpi;

  /// <summary>The layers and sets, the topmost first.</summary>
  public IReadOnlyList<SaiLayer> Layers => this._document.Layers;

  /// <summary>The layers that are visible in the application, but not in the picture made here: linework, and any with a mask, a paper texture, a fringe or the mode binary color.</summary>
  public IReadOnlyList<SaiLayer> UndrawnLayers => _Visible(this.Layers).Where(SaiCompositor.IsUndrawn).ToList();

  /// <summary>The small copy of the picture on white that the application keeps, or null.</summary>
  public RawImage? Thumbnail {
    get {
      if (this._volume.Read(SaiDocument.ThumbnailPath) is not { Length: > SaiWriter.ThumbnailHeaderSize } data || !data.AsSpan(8, 4).SequenceEqual("BM32"u8))
        return null;

      var (width, height) = (BinaryPrimitives.ReadUInt32LittleEndian(data), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)));
      if (width == 0 || height == 0 || (ulong)width * height > (ulong)(data.Length - SaiWriter.ThumbnailHeaderSize) / 4)
        return null;

      return new() { Width = (int)width, Height = (int)height, Format = PixelFormat.Bgra32, PixelData = data.AsSpan(SaiWriter.ThumbnailHeaderSize, (int)(width * height * 4)).ToArray() };
    }
  }

  /// <summary>Lays all layers over each other that can be drawn; <see cref="UndrawnLayers"/> are left out.</summary>
  public RawImage Flatten() => this._Picture(new SaiCompositor(this._document).Flatten(this.Layers));

  /// <summary>Draws one layer alone, without its opacity, mask and blend mode. A set is laid together on a clear ground first.</summary>
  /// <exception cref="NotSupportedException">The layer has no pixels.</exception>
  public RawImage Draw(SaiLayer layer) {
    ArgumentNullException.ThrowIfNull(layer);
    if (layer.Kind is not (SaiLayerKind.Raster or SaiLayerKind.Set))
      throw new NotSupportedException($"The layer '{layer.Name}' has no pixels in colour, it is of the kind {layer.Kind}.");

    return this._Picture(new SaiCompositor(this._document).Draw(layer));
  }

  /// <exception cref="NotSupportedException">A visible layer cannot be drawn.</exception>
  public static RawImage ToRawImage(SaiFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.UndrawnLayers is [var layer, ..])
      throw new NotSupportedException($"The layer '{layer.Name}' cannot be drawn, so the picture would be another one: {_Reason(layer)}.");

    return file.Flatten();
  }

  /// <summary>Tells of the picture without unpacking it. The files in a document may lie anywhere, so this needs all of it.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!SaiVolume.HasSignature(header))
      return null;

    try {
      var document = SaiReader.Read(new(header.ToArray()), header.Length, true);
      return new(document.Width, document.Height, 32, nameof(PixelFormat.Rgba32), "RLE", 1);
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  /// <summary>Makes a document of one layer that is the picture.</summary>
  public static SaiFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(image));
    if ((long)image.Width * image.Height > SaiDocument.MaximumPixels || Math.Max(image.Width, image.Height) > SaiDocument.MaximumEdge)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is too large for a canvas.", nameof(image));

    return SaiReader.FromBytes(SaiWriter.Assemble(image));
  }

  private RawImage _Picture(byte[] pixels) => new() {
    Width = this.Width,
    Height = this.Height,
    Format = PixelFormat.Rgba32,
    PixelData = pixels,
    Metadata = new() { DpiX = this.Dpi, DpiY = this.Dpi }
  };

  private static string _Reason(SaiLayer layer) => layer switch {
    { Kind: SaiLayerKind.Linework } => "it consists of strokes",
    { Kind: not (SaiLayerKind.Raster or SaiLayerKind.Set) } => $"it is of the kind {layer.Kind}",
    { Mask: not null } => "it has a mask",
    { Texture: not null } => $"it has the paper texture '{layer.Texture}'",
    { HasFringe: true } => "it has a fringe",
    _ => $"it has the blend mode {layer.BlendMode}"
  };

  /// <summary>All layers that are seen, and not those of a hidden set or clipped to a hidden layer.</summary>
  private static IEnumerable<SaiLayer> _Visible(IReadOnlyList<SaiLayer> layers) {
    var isBaseSeen = true;
    for (var i = layers.Count - 1; i >= 0; --i) {
      var layer = layers[i];
      var isSeen = layer is { IsVisible: true, Opacity: > 0 };
      if (!layer.IsClipped || i == layers.Count - 1)
        isBaseSeen = isSeen;
      if (!isSeen || !isBaseSeen)
        continue;

      yield return layer;
      foreach (var child in _Visible(layer.Children))
        yield return child;
    }
  }
}
