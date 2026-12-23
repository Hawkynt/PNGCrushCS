using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.PvrLegacy;

/// <summary>A legacy PowerVR texture: the 44-byte version 1 header or the 52-byte version 2 header with <c>PVR!</c>.</summary>
/// <remarks>
/// Shares <c>.pvr</c> with PowerVR v3 (<c>Formats/Pvr</c>, magic <c>PVR\x03</c>) and Sega Dreamcast
/// textures (<c>Formats/DreamcastPvr</c>, GBIX/PVRT chunks); this one is told apart by its header
/// size word and, for version 2, the <c>PVR!</c> identifier at offset 44. All fields are
/// little-endian. The data holds each surface in turn, every mipmap level of it largest first.
/// See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x50, 0x56, 0x52, 0x21], 44)]
[FormatDetectionPriority(90)]
public readonly record struct PvrLegacyFile
  : IImageFormatReader<PvrLegacyFile>, IImageToRawImage<PvrLegacyFile>, IImageFromRawImage<PvrLegacyFile>,
    IImageFormatWriter<PvrLegacyFile>, IMultiImageFileFormat<PvrLegacyFile>, IImageInfoReader<PvrLegacyFile> {

  /// <summary>Header size of version 1, which is also its only identification.</summary>
  public const int HeaderSizeV1 = 44;

  /// <summary>Header size of version 2.</summary>
  public const int HeaderSizeV2 = 52;

  /// <summary>The version 2 identifier at offset 44, <c>PVR!</c>.</summary>
  public const uint IdentifierV2 = 0x21525650;

  /// <summary>Flag: the file holds mipmap levels below the top one.</summary>
  public const uint FlagMipMap = 1 << 8;

  /// <summary>Flag: uncompressed texels are stored in twiddled (Morton) order.</summary>
  public const uint FlagTwiddle = 1 << 9;

  /// <summary>Flag: the texture holds normals for a bump map.</summary>
  public const uint FlagBumpMap = 1 << 10;

  /// <summary>Flag: the surfaces are the six faces of a cube map.</summary>
  public const uint FlagCubeMap = 1 << 12;

  /// <summary>Flag: the surfaces are the slices of a volume texture.</summary>
  public const uint FlagVolume = 1 << 14;

  /// <summary>Flag: the texture has transparency.</summary>
  public const uint FlagAlpha = 1 << 15;

  /// <summary>Flag: the rows are stored bottom first.</summary>
  public const uint FlagVerticalFlip = 1 << 16;

  static string IImageFormatMetadata<PvrLegacyFile>.PrimaryExtension => ".pvr";
  static string[] IImageFormatMetadata<PvrLegacyFile>.FileExtensions => [".pvr"];
  static FormatCapability IImageFormatMetadata<PvrLegacyFile>.Capabilities => FormatCapability.MultiImage;
  static PvrLegacyFile IImageFormatReader<PvrLegacyFile>.FromSpan(ReadOnlySpan<byte> data) => PvrLegacyReader.FromSpan(data);
  static byte[] IImageFormatWriter<PvrLegacyFile>.ToBytes(PvrLegacyFile file) => PvrLegacyWriter.ToBytes(file);

  /// <summary>A version 2 header, or a version 1 header whose fields are all plausible; anything else is left to other formats.</summary>
  static bool? IImageFormatMetadata<PvrLegacyFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => PvrLegacyReader.IsHeader(header) ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!PvrLegacyReader.IsHeader(header))
      return null;

    var file = PvrLegacyReader.ReadHeader(header);
    return new(file.Width, file.Height, PvrLegacyCodec.BitsPerPixel(file.PixelType), file.PixelType.ToString(),
      PvrLegacyCodec.Compression(file.PixelType), file.SurfaceCount);
  }

  /// <summary>1 for the 44-byte header, 2 for the 52-byte one.</summary>
  public int Version { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Mipmap levels below the top one, as the header counts them.</summary>
  public int MipMapCount { get; init; }

  /// <summary>The pixel type, the low byte of the header's format word.</summary>
  public PvrLegacyPixelType PixelType { get; init; }

  /// <summary>The flags, the format word without its low byte.</summary>
  public uint Flags { get; init; }

  /// <summary>The header's bit count.</summary>
  public int BitCount { get; init; }

  public uint RedMask { get; init; }
  public uint GreenMask { get; init; }
  public uint BlueMask { get; init; }
  public uint AlphaMask { get; init; }

  /// <summary>The header's surface count (version 2), or 1.</summary>
  public int NumSurfaces { get; init; }

  /// <summary>Every surface, each with all its mipmap levels, as stored.</summary>
  public byte[] Data { get; init; }

  /// <summary>Faces a surface group holds: six for a cube map, else one.</summary>
  public int FaceCount => (this.Flags & FlagCubeMap) != 0 ? 6 : 1;

  /// <summary>The surfaces stored, as the PowerVR SDK counts them: whole groups of faces, at least one.</summary>
  public int SurfaceCount => Math.Max(1, this.NumSurfaces / this.FaceCount) * this.FaceCount;

  /// <summary>Levels a surface holds.</summary>
  public int LevelCount => this.MipMapCount + 1;

  /// <summary>The bytes one surface takes.</summary>
  public long SurfaceSize => PvrLegacyCodec.SurfaceSize(this.PixelType, this.Width, this.Height, this.LevelCount);

  /// <summary>Decodes the top level of the first surface.</summary>
  public static RawImage ToRawImage(PvrLegacyFile file) => ToRawImage(file, 0);

  public static int ImageCount(PvrLegacyFile file) => file.SurfaceCount;

  /// <summary>Decodes the top level of one surface: a cube face, a volume slice or an array member.</summary>
  public static RawImage ToRawImage(PvrLegacyFile file, int index) {
    if (index < 0 || index >= file.SurfaceCount)
      throw new ArgumentOutOfRangeException(nameof(index), $"The texture holds {file.SurfaceCount} surfaces.");

    if (!PvrLegacyCodec.IsSupported(file.PixelType))
      throw new NotSupportedException($"This legacy PVR texture cannot be decoded: {PvrLegacyCodec.RefusalReason((byte)file.PixelType)}.");

    var surface = file.SurfaceSize;
    var level = PvrLegacyCodec.LevelSize(file.PixelType, file.Width, file.Height);
    if (file.Data == null || file.Data.Length < surface * (index + 1))
      throw new InvalidDataException($"The texture data ends before surface {index}.");

    var twiddled = (file.Flags & FlagTwiddle) != 0 && !PvrLegacyCodec.IsCompressed(file.PixelType);
    var rgba = PvrLegacyCodec.Decode(file.PixelType, file.Data.AsSpan((int)(surface * index), (int)level), file.Width, file.Height, twiddled);
    if ((file.Flags & FlagVerticalFlip) != 0)
      _FlipRows(rgba, file.Width * 4);

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Stores the picture as a version 2 OpenGL RGBA8888 texture without mipmaps, which keeps every pixel.</summary>
  public static PvrLegacyFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException($"A legacy PVR of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var rgba = image.ToRgba32();
    var opaque = true;
    for (var i = 3; i < rgba.Length && opaque; i += 4)
      opaque = rgba[i] == 0xFF;

    return new() {
      Version = 2,
      Width = image.Width,
      Height = image.Height,
      PixelType = PvrLegacyPixelType.GlRgba8888,
      Flags = opaque ? 0 : FlagAlpha,
      BitCount = 32,
      RedMask = 0x000000FF,
      GreenMask = 0x0000FF00,
      BlueMask = 0x00FF0000,
      AlphaMask = 0xFF000000,
      NumSurfaces = 1,
      Data = rgba.AsSpan(0, image.Width * image.Height * 4).ToArray(),
    };
  }

  private static void _FlipRows(byte[] rgba, int stride) {
    var rows = rgba.Length / stride;
    var swap = new byte[stride];
    for (var top = 0; top < rows / 2; ++top) {
      var bottom = rows - 1 - top;
      rgba.AsSpan(top * stride, stride).CopyTo(swap);
      rgba.AsSpan(bottom * stride, stride).CopyTo(rgba.AsSpan(top * stride));
      swap.CopyTo(rgba.AsSpan(bottom * stride));
    }
  }
}
