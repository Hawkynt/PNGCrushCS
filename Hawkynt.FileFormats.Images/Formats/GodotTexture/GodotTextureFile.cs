using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Basis;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Core;
using FileFormat.Ktx;
using FileFormat.Png;
using FileFormat.WebP;

namespace FileFormat.GodotTexture;

/// <summary>How a Godot texture stores its pixels (<c>CompressedTexture2D::DataFormat</c>).</summary>
public enum GodotDataFormat {
  /// <summary>Raw <see cref="GodotImageFormat"/> texels, every mip level after the first.</summary>
  Image = 0,

  /// <summary>One PNG per level, each prefixed with Godot's <c>"PNG "</c> tag.</summary>
  Png = 1,

  /// <summary>One WebP per level (Godot 3 prefixes each with <c>"WEBP"</c>).</summary>
  WebP = 2,

  /// <summary>A Basis Universal payload behind a four-byte transcode hint (Godot 4 only).</summary>
  BasisUniversal = 3,
}

/// <summary>
/// A Godot engine imported texture: Godot 4's <c>.ctex</c> (<c>GST2</c>) or Godot 3's <c>.stex</c> (<c>GDST</c>).
/// </summary>
/// <remarks>
/// The header (size, flags, streaming limit) is followed by the picture in one of four data formats:
/// raw texels in an <c>Image::Format</c> (uncompressed, BCn, ETC/EAC, ASTC, Godot 3's PVRTC), PNG or
/// WebP per mip level, or a Basis Universal payload. Reading decodes the largest level; the writer
/// stores whatever the model holds, and <see cref="FromRawImage"/> builds a lossless Godot 4 PNG
/// texture. See SPEC.md for the layout, sources and what is refused.
/// </remarks>
[FormatMagicBytes([0x47, 0x53, 0x54, 0x32])]
[FormatMagicBytes([0x47, 0x44, 0x53, 0x54])]
public readonly record struct GodotTextureFile :
  IImageFormatReader<GodotTextureFile>, IImageToRawImage<GodotTextureFile>, IImageFromRawImage<GodotTextureFile>,
  IImageFormatWriter<GodotTextureFile>, IImageInfoReader<GodotTextureFile> {

  static string IImageFormatMetadata<GodotTextureFile>.PrimaryExtension => ".ctex";
  static string[] IImageFormatMetadata<GodotTextureFile>.FileExtensions => [".ctex", ".stex"];
  static GodotTextureFile IImageFormatReader<GodotTextureFile>.FromSpan(ReadOnlySpan<byte> data) => GodotTextureReader.FromSpan(data);
  static byte[] IImageFormatWriter<GodotTextureFile>.ToBytes(GodotTextureFile file) => GodotTextureWriter.ToBytes(file);

  /// <summary><c>FORMAT_BIT_HAS_MIPMAPS</c> of the format-flags word.</summary>
  public const uint FlagHasMipmaps = 1u << 23;

  /// <summary>Godot 3's <c>FORMAT_BIT_PNG</c>.</summary>
  public const uint Godot3FlagPng = 1u << 20;

  /// <summary>Godot 3's <c>FORMAT_BIT_WEBP</c>.</summary>
  public const uint Godot3FlagWebP = 1u << 21;

  /// <summary>Godot 3's <c>FORMAT_BIT_STREAM</c>.</summary>
  public const uint Godot3FlagStream = 1u << 22;

  /// <summary>Godot 3 keeps the <c>Image::Format</c> in the low twenty bits of the format word.</summary>
  public const uint Godot3FormatMask = (1u << 20) - 1;

  /// <summary>3 for a <c>GDST</c> file, 4 for a <c>GST2</c> file.</summary>
  public int EngineVersion { get; init; }

  /// <summary>The texture's width as the header states it.</summary>
  public int Width { get; init; }

  /// <summary>The texture's height as the header states it.</summary>
  public int Height { get; init; }

  /// <summary>The width of the stored picture: Godot 4's image header, Godot 3's header width.</summary>
  public int StoredWidth { get; init; }

  /// <summary>The height of the stored picture: Godot 4's image header, Godot 3's header height.</summary>
  public int StoredHeight { get; init; }

  /// <summary>Godot 3's size override (0 when none).</summary>
  public int CustomWidth { get; init; }

  /// <summary>Godot 3's size override (0 when none).</summary>
  public int CustomHeight { get; init; }

  /// <summary>Godot 3's texture flags (filter, repeat, mipmaps …); 0 for Godot 4.</summary>
  public uint TextureFlags { get; init; }

  /// <summary>
  /// The format-flags word: Godot 4's detect-3D/normal/roughness bits; Godot 3's data-format and
  /// detect bits with the image format in the low twenty bits.
  /// </summary>
  public uint FormatFlags { get; init; }

  /// <summary>Godot 4's mipmap limit (−1 when unset).</summary>
  public int MipmapLimit { get; init; } = -1;

  /// <summary>How the payload is stored.</summary>
  public GodotDataFormat DataFormat { get; init; }

  /// <summary>The <c>Image::Format</c> the engine loads the texture as, mapped to Godot 4 numbering.</summary>
  public GodotImageFormat ImageFormat { get; init; }

  /// <summary>Mip levels beyond the first, as Godot 4's inner header counts them.</summary>
  public int Mipmaps { get; init; }

  /// <summary>
  /// The stored payloads: one per level for PNG and WebP (with any Godot tag), the whole mip chain for
  /// raw images, the transcode hint and Basis file for Basis Universal.
  /// </summary>
  public IReadOnlyList<byte[]> Payloads { get; init; } = [];

  public GodotTextureFile() { }

  public static GodotTextureFile FromSpan(ReadOnlySpan<byte> data) => GodotTextureReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var parsed = GodotTextureReader.ReadHeader(header);
    if (parsed is not { } h)
      return null;

    var (bits, mode) = h.DataFormat switch {
      GodotDataFormat.Png => (32, "PNG"),
      GodotDataFormat.WebP => (32, "WebP"),
      GodotDataFormat.BasisUniversal => (32, "Basis Universal"),
      _ => (GodotImageFormats.Block(h.ImageFormat) != null ? 32 : Math.Max(8, GodotImageFormats.TexelBytes(h.ImageFormat) * 8), h.ImageFormat.ToString()),
    };
    return new(h.Width, h.Height, bits, "RGBA", mode);
  }

  /// <summary>Decodes the largest mip level.</summary>
  public static RawImage ToRawImage(GodotTextureFile file) {
    if (file.Payloads is not { Count: > 0 })
      throw new InvalidOperationException("The Godot texture holds no payload.");

    var payload = file.Payloads[0];
    switch (file.DataFormat) {
      case GodotDataFormat.Png:
        if (payload.Length < 4 || !payload.AsSpan().StartsWith("PNG "u8))
          throw new InvalidDataException("A Godot PNG payload must start with the \"PNG \" tag.");
        return _Checked(file, GodotImageFormats.ConvertTo(PngFile.ToRawImage(PngReader.FromSpan(payload.AsSpan(4))), file.ImageFormat));

      case GodotDataFormat.WebP: {
        var span = payload.AsSpan();
        if (span.StartsWith("WEBP"u8) && span.Length >= 8 && span[4..].StartsWith("RIFF"u8))
          span = span[4..];
        if (!span.StartsWith("RIFF"u8))
          throw new InvalidDataException("A Godot WebP payload must hold a RIFF WebP file.");
        return _Checked(file, GodotImageFormats.ConvertTo(WebPFile.ToRawImage(WebPReader.FromSpan(span)), file.ImageFormat));
      }

      case GodotDataFormat.BasisUniversal:
        return _DecodeBasis(payload);

      default:
        return GodotImageFormats.Decode(file.ImageFormat, payload, file.StoredWidth, file.StoredHeight);
    }
  }

  /// <summary>Wraps any picture as a lossless Godot 4 texture: one RGBA8 PNG, no mipmaps.</summary>
  public static GodotTextureFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 16384 || image.Height is <= 0 or > 16384)
      throw new ArgumentException($"A Godot texture is 1 to 16384 pixels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = new RawImage { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgba32, PixelData = image.ToRgba32() };
    var png = PngWriter.ToBytes(PngFile.FromRawImage(rgba));
    var payload = new byte[png.Length + 4];
    "PNG "u8.CopyTo(payload);
    png.CopyTo(payload, 4);
    return new() {
      EngineVersion = 4, Width = image.Width, Height = image.Height, StoredWidth = image.Width, StoredHeight = image.Height, MipmapLimit = -1,
      DataFormat = GodotDataFormat.Png, ImageFormat = GodotImageFormat.RGBA8, Payloads = [payload],
    };
  }

  /// <summary>An embedded picture must have the size the header gives its largest level.</summary>
  private static RawImage _Checked(GodotTextureFile file, RawImage image) {
    if (image.Width != file.StoredWidth || image.Height != file.StoredHeight)
      throw new InvalidDataException($"The embedded picture is {image.Width}×{image.Height} but the Godot header says {file.StoredWidth}×{file.StoredHeight}.");
    return image;
  }

  /// <summary>
  /// <c>basis_universal_unpacker</c>: a little-endian transcode hint (R, RG, RGB, RGBA, RG-as-RA, HDR RGB;
  /// bit 31 set when a KTX2 file follows instead of a <c>.basis</c> file), then the file.
  /// </summary>
  private static RawImage _DecodeBasis(byte[] payload) {
    if (payload.Length < 8)
      throw new InvalidDataException("The Godot Basis Universal payload is truncated.");

    var hint = BinaryPrimitives.ReadUInt32LittleEndian(payload);
    var isKtx2 = (hint & 0x80000000u) != 0;
    var channels = hint & 0x7FFFFFFFu;
    if (channels > 5)
      throw new InvalidDataException($"Godot Basis Universal decompress format {channels} does not exist.");

    var body = payload.AsSpan(4);
    var image = isKtx2 ? KtxFile.ToRawImage(KtxReader.FromSpan(body)) : BasisFile.ToRawImage(BasisReader.FromSpan(body));
    if (channels == 5 || image.Format != PixelFormat.Rgba32)
      return image;

    var rgba = image.PixelData;
    switch (channels) {
      case 0: // RG
        for (var i = 0; i < rgba.Length; i += 4) {
          rgba[i + 2] = 0;
          rgba[i + 3] = 255;
        }

        break;
      case 3: // RG stored as RA
        BlockTexture.RaToRg(rgba);
        break;
      case 4: // R
        for (var i = 0; i < rgba.Length; i += 4) {
          rgba[i + 1] = 0;
          rgba[i + 2] = 0;
          rgba[i + 3] = 255;
        }

        break;
    }

    return image;
  }
}
