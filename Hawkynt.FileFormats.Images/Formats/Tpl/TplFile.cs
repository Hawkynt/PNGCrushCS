using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tpl;

/// <summary>The extended header of a TPLx file: the true size of a picture stored under another shape.</summary>
/// <param name="Width">The real width.</param>
/// <param name="Height">The real height.</param>
/// <param name="Icons">The number of cup icons the picture holds.</param>
public readonly record struct TplExtension(uint Width, uint Height, uint Icons);

/// <summary>A Nintendo GameCube / Wii texture palette library (TPL): one or more GX pictures, each with an optional palette.</summary>
/// <remarks>Everything is big-endian; the pixels are decoded by the shared <see cref="GxTextureCodec"/>. See SPEC.md.</remarks>
[FormatMagicBytes([0x00, 0x20, 0xAF, 0x30])]
// Ahead of CGM, whose binary encoding claims any file opening with the word 0x0020 to 0x003F.
[FormatDetectionPriority(90)]
[FormatMimeType("image/x-nintendo-tpl")]
public sealed record TplFile
  : IImageFormatReader<TplFile>, IImageToRawImage<TplFile>, IImageFromRawImage<TplFile>, IImageFormatWriter<TplFile>, IImageInfoReader<TplFile>, IMultiImageFileFormat<TplFile> {

  /// <summary>The magic, also read as the version number 2142000.</summary>
  public const uint Magic = 0x0020AF30;

  /// <summary>The magic of the TPLx extended header at offset 0x0C.</summary>
  public const uint ExtensionMagic = 0x54504C78;

  internal const int HeaderSize = 0x0C;
  internal const int ExtendedHeaderSize = 0x1C;
  internal const int ImageHeaderSize = 0x24;
  internal const int PaletteHeaderSize = 0x0C;

  static string IImageFormatMetadata<TplFile>.PrimaryExtension => ".tpl";
  static string[] IImageFormatMetadata<TplFile>.FileExtensions => [".tpl"];
  static FormatCapability IImageFormatMetadata<TplFile>.Capabilities => FormatCapability.MultiImage;
  static TplFile IImageFormatReader<TplFile>.FromSpan(ReadOnlySpan<byte> data) => TplReader.FromSpan(data);
  static TplFile IImageFormatReader<TplFile>.FromFile(FileInfo file) => TplReader.FromFile(file);
  static byte[] IImageFormatWriter<TplFile>.ToBytes(TplFile file) => TplWriter.ToBytes(file);

  /// <summary>The pictures in image-table order.</summary>
  public IReadOnlyList<TplImage> Images { get; init; } = [];

  /// <summary>The TPLx extended header, or <c>null</c> for a plain TPL.</summary>
  public TplExtension? Extension { get; init; }

  public static int ImageCount(TplFile file) => file.Images.Count;

  /// <summary>Reads the size and format of the first picture and the picture count.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (count, format, width, height) = TplReader.ReadFirstImageHeader(header);
      return new(width, height, GxTextureCodec.BlockShape(format).Bits, $"GX {format}", format == GxTextureFormat.Cmpr ? "CMPR" : null, count);
    } catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or NotSupportedException) {
      return null;
    }
  }

  /// <summary>Decodes the first picture.</summary>
  public static RawImage ToRawImage(TplFile file) => ToRawImage(file, 0);

  /// <summary>Decodes picture <paramref name="index"/> at its first level.</summary>
  /// <remarks>
  /// An indexed picture without a palette header is drawn with a grey ramp. In a TPLx file the
  /// picture is drawn at the real size of the extended header when its texels cover it, since the
  /// stored blocks are the same in either shape.
  /// </remarks>
  public static RawImage ToRawImage(TplFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Images.Count);
    var image = file.Images[index];
    var (width, height) = DecodedSize(file, image);
    var palette = GxTextureCodec.BuildPalette(image.Format, image.PaletteFormat, image.PaletteData, image.PaletteData == null);
    var rgba = new byte[checked(width * height * 4)];
    GxTextureCodec.Decode(image.Format, image.TextureData, width, height, rgba, palette);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>The size a picture is drawn at: its own, or the real size a TPLx header gives when the texels cover it.</summary>
  internal static (int Width, int Height) DecodedSize(TplFile file, TplImage image) {
    if (file.Extension is { } x && x.Width is > 0 and <= 0xFFFF && x.Height is > 0 and <= 0x7FFFFFFF / 0x10000
        && GxTextureCodec.GetDataSize(image.Format, (int)x.Width, (int)x.Height) <= image.TextureData.Length
        && GxTextureCodec.BlockShape(image.Format).Width is var bw && x.Width % bw == 0 && image.Width % bw == 0)
      return ((int)x.Width, (int)x.Height);

    return (image.Width, image.Height);
  }

  /// <summary>Builds a one-picture TPL holding the picture losslessly in RGBA8, without smaller levels.</summary>
  public static TplFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A TPL picture of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var data = new byte[GxTextureCodec.GetDataSize(GxTextureFormat.Rgba8, image.Width, image.Height)];
    GxTextureCodec.Encode(GxTextureFormat.Rgba8, image.ToRgba32(), image.Width, image.Height, data);
    return new() {
      Images = [new TplImage { Format = GxTextureFormat.Rgba8, Width = image.Width, Height = image.Height, TextureData = data }],
    };
  }
}
