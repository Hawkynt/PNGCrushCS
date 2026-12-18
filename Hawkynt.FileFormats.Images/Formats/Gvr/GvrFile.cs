using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gvr;

/// <summary>Which global-index chunk, if any, precedes the GVRT chunk.</summary>
public enum GvrGlobalIndexKind {
  None,

  /// <summary><c>GBIX</c>, as GameCube games write it.</summary>
  Gbix,

  /// <summary><c>GCIX</c>, as Wii games write it.</summary>
  Gcix,
}

/// <summary>The flags in the low nibble of GVRT byte 0x0A.</summary>
[Flags]
public enum GvrFlags : byte {
  None = 0,
  Mipmaps = 0x1,
  ExternalPalette = 0x2,
  InternalPalette = 0x8,
}

/// <summary>In-memory representation of a Sega GVR texture (GameCube / Wii): a GX texture behind a GBIX/GCIX and GVRT header.</summary>
/// <remarks>
/// Chunk lengths are little-endian; the global index, the size and every pixel are big-endian. The
/// pixel data is any GX format, decoded by the shared <see cref="GxTextureCodec"/>. See SPEC.md.
/// </remarks>
public readonly record struct GvrFile
  : IImageFormatReader<GvrFile>, IImageToRawImage<GvrFile>, IImageFromRawImage<GvrFile>, IImageFormatWriter<GvrFile> {

  static string IImageFormatMetadata<GvrFile>.PrimaryExtension => ".gvr";
  static string[] IImageFormatMetadata<GvrFile>.FileExtensions => [".gvr"];
  static GvrFile IImageFormatReader<GvrFile>.FromSpan(ReadOnlySpan<byte> data) => GvrReader.FromSpan(data);
  static GvrFile IImageFormatReader<GvrFile>.FromFile(FileInfo file) => GvrReader.FromFile(file);
  static byte[] IImageFormatWriter<GvrFile>.ToBytes(GvrFile file) => GvrWriter.ToBytes(file);
  static bool? IImageFormatMetadata<GvrFile>.MatchesSignature(ReadOnlySpan<byte> header) => GvrReader.FindGvrt(header) >= 0 ? true : null;

  /// <summary>The global-index chunk kind.</summary>
  public GvrGlobalIndexKind GlobalIndexKind { get; init; }

  /// <summary>The global index, which the games use to share textures.</summary>
  public uint GlobalIndex { get; init; }

  /// <summary>The flags of GVRT byte 0x0A.</summary>
  public GvrFlags Flags { get; init; }

  /// <summary>The palette format, from the high nibble of byte 0x0A; meaningful for indexed formats.</summary>
  public GxPaletteFormat PaletteFormat { get; init; }

  /// <summary>The GX texture format.</summary>
  public GxTextureFormat Format { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The palette as stored, two bytes an entry; from the file when internal, from the .gvp beside it when external, otherwise <c>null</c>.</summary>
  public byte[]? PaletteData { get; init; }

  /// <summary>The first level, encoded as stored.</summary>
  public byte[] TextureData { get; init; }

  /// <summary>The smaller levels, encoded as stored, largest first; each at least 32 bytes.</summary>
  public byte[][] MipMaps { get; init; }

  /// <summary>Decodes the first level to RGBA.</summary>
  /// <remarks>An indexed texture whose external palette is absent is drawn with a grey ramp, as PuyoTools does.</remarks>
  public static RawImage ToRawImage(GvrFile file) {
    var rgba = new byte[checked(file.Width * file.Height * 4)];
    var entries = GxTextureCodec.PaletteEntries(file.Format);
    byte[] palette = [];
    if (entries > 0) {
      palette = new byte[entries * 4];
      if (file.PaletteData is { } stored && stored.Length >= entries * 2)
        GxTextureCodec.DecodePalette(file.PaletteFormat, stored, entries, palette);
      else
        for (var i = 0; i < entries; ++i) {
          var grey = (byte)(i * 0xFF / entries);
          palette[i * 4] = palette[i * 4 + 1] = palette[i * 4 + 2] = grey;
          palette[i * 4 + 3] = 0xFF;
        }
    }

    GxTextureCodec.Decode(file.Format, file.TextureData, file.Width, file.Height, rgba, palette);
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Builds a lossless RGBA8 texture with a GBIX index of nought and no smaller levels.</summary>
  public static GvrFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A GVR texture of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var data = new byte[GxTextureCodec.GetDataSize(GxTextureFormat.Rgba8, image.Width, image.Height)];
    GxTextureCodec.Encode(GxTextureFormat.Rgba8, image.ToRgba32(), image.Width, image.Height, data);
    return new() {
      GlobalIndexKind = GvrGlobalIndexKind.Gbix,
      Format = GxTextureFormat.Rgba8,
      Width = image.Width,
      Height = image.Height,
      TextureData = data,
      MipMaps = [],
    };
  }
}
