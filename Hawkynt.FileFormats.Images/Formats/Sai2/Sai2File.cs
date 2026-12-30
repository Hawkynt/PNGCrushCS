using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Sai2;

/// <summary>A document of PaintTool SAI 2 (<c>.sai2</c>): a finished picture and the layers it was made of.</summary>
/// <remarks>
/// <para>
/// The picture is the finished one the application keeps in the document, so it is right whatever the layers are.
/// Every layer of pixels can be drawn alone.
/// </para>
/// <para>
/// A picture is written as a document of one layer, with the finished picture beside it, and comes back exactly. A
/// file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("application/x-sai2")]
[VerifiedBy(ConformanceOracle.None)] // The pictures and layers of real documents, unpacked and packed anew, come out byte for byte; the application itself has read no written file.
public sealed class Sai2File :
  IImageFormatReader<Sai2File>, IImageToRawImage<Sai2File>,
  IImageFromRawImage<Sai2File>, IImageFormatWriter<Sai2File>, IImageInfoReader<Sai2File> {

  internal const string PictureTag = "intg";

  static string IImageFormatMetadata<Sai2File>.PrimaryExtension => ".sai2";
  static string[] IImageFormatMetadata<Sai2File>.FileExtensions => [".sai2"];
  static bool? IImageFormatMetadata<Sai2File>.MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith(Sai2Container.Signature) ? true : null;
  static Sai2File IImageFormatReader<Sai2File>.FromSpan(ReadOnlySpan<byte> data) => Sai2Reader.FromSpan(data);
  static byte[] IImageFormatWriter<Sai2File>.ToBytes(Sai2File file) => Sai2Writer.ToBytes(file);

  private readonly Sai2Container _container;

  internal Sai2File(byte[] data, Sai2Container container, IReadOnlyList<Sai2Layer> layers) => (this.Data, this._container, this.Layers) = (data, container, layers);

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  public int Width => this._container.Width;
  public int Height => this._container.Height;

  /// <summary>The resolution in dots an inch.</summary>
  public double? Dpi => this._container.Dpi;

  /// <summary>Whether the canvas is clear below its layers.</summary>
  public bool HasClearCanvas => this._container.HasOpacity;

  /// <summary>The layers and folders, the topmost first.</summary>
  public IReadOnlyList<Sai2Layer> Layers { get; }

  /// <summary>The small picture for lists of documents, or null. Only large canvases have one.</summary>
  public RawImage? Thumbnail => this._container.Read(Sai2Thumbnail.Tag).Select(static chunk => Sai2Thumbnail.Read(chunk.Data.Span)).FirstOrDefault();

  /// <summary>Draws one layer alone, without its opacity, mask and blend mode.</summary>
  /// <exception cref="NotSupportedException">The layer does not consist of pixels.</exception>
  public RawImage Draw(Sai2Layer layer) {
    ArgumentNullException.ThrowIfNull(layer);
    if (layer.Kind != Sai2LayerKind.Raster)
      throw new NotSupportedException($"The layer '{layer.Name}' has no pixels, it is of the kind {layer.Kind}.");

    return this._Picture(Sai2LayerCodec.Draw(layer, this.Width, this.Height));
  }

  public static RawImage ToRawImage(Sai2File file) {
    ArgumentNullException.ThrowIfNull(file);
    var container = file._container;
    if (container.Read(PictureTag).Select(static chunk => chunk.Data).FirstOrDefault() is not { IsEmpty: false } data)
      throw new InvalidDataException("The document lacks its finished picture.");

    return file._Picture(Sai2Integrated.Unpack(data, container.Width, container.Height, container.HasOpacity ? 4 : 3));
  }

  /// <summary>Tells of the picture without unpacking it.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => Sai2Container.TryReadHeader(header, out var width, out var height, out _) ? new(width, height, 32, nameof(PixelFormat.Rgba32), "DPCM", 1) : null;

  /// <summary>Makes a document of one layer that is the picture.</summary>
  public static Sai2File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(image));
    if ((long)image.Width * image.Height > Sai2Container.MaximumPixels || Math.Max(image.Width, image.Height) > Sai2Container.MaximumEdge)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is too large for a canvas.", nameof(image));

    return Sai2Reader.FromBytes(Sai2Writer.Assemble(image));
  }

  private RawImage _Picture(byte[] pixels) => new() {
    Width = this.Width,
    Height = this.Height,
    Format = PixelFormat.Rgba32,
    PixelData = pixels,
    Metadata = new() { DpiX = this.Dpi, DpiY = this.Dpi }
  };
}
