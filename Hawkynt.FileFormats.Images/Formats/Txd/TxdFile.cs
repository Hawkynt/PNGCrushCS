using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using FileFormat.XboxXpr;

namespace FileFormat.Txd;

/// <summary>
/// A RenderWare texture dictionary (<c>.txd</c>; GTA III/VC/SA, Burnout and other RenderWare titles):
/// a <c>TextureDictionary</c> chunk holding <c>TextureNative</c> chunks, one per texture.
/// </summary>
/// <remarks>
/// Converted from librw (MIT): the chunk headers and library stamps, the dictionary struct and the
/// D3D8, D3D9 and Xbox native-texture structs; Xbox texels are unswizzled with the NV2A Z order
/// shared with <c>Formats/XboxXpr</c>. Every texture is one image of
/// <see cref="IMultiImageFileFormat{TSelf}"/>, in dictionary order, decoded at its largest level.
/// PS2 native textures are decoded from their GS transfer layout (see <see cref="TxdPs2"/>);
/// GameCube native textures are decoded from their GX texels (see <see cref="TxdGameCube"/>). The writer serialises the
/// model; <see cref="FromRawImage"/> makes one D3D9 8888 texture. See SPEC.md.
/// </remarks>
public readonly record struct TxdFile :
  IImageFormatReader<TxdFile>, IImageToRawImage<TxdFile>, IImageFromRawImage<TxdFile>,
  IImageFormatWriter<TxdFile>, IMultiImageFileFormat<TxdFile>, IImageInfoReader<TxdFile> {

  static string IImageFormatMetadata<TxdFile>.PrimaryExtension => ".txd";
  static string[] IImageFormatMetadata<TxdFile>.FileExtensions => [".txd"];
  static TxdFile IImageFormatReader<TxdFile>.FromSpan(ReadOnlySpan<byte> data) => TxdReader.FromSpan(data);
  static byte[] IImageFormatWriter<TxdFile>.ToBytes(TxdFile file) => TxdWriter.ToBytes(file);
  static FormatCapability IImageFormatMetadata<TxdFile>.Capabilities => FormatCapability.MultiImage;

  internal const uint ChunkStruct = 0x01;
  internal const uint ChunkString = 0x02;

  /// <summary>Bytes of the PS2 raster struct (librw <c>StreamRasterExt</c>).</summary>
  internal const int Ps2RasterHeaderSize = 64;
  internal const uint ChunkExtension = 0x03;
  internal const uint ChunkTextureNative = 0x15;
  internal const uint ChunkTextureDictionary = 0x16;

  public const uint PlatformPs2 = 4;
  public const uint PlatformXbox = 5;
  public const uint PlatformD3D8 = 8;
  public const uint PlatformD3D9 = 9;

  /// <summary>GameCube native textures: platform 6, stored big-endian like the rest of their struct.</summary>
  public const uint PlatformGameCube = 6;

  /// <summary>The FOURCC <c>PS2\0</c> PS2 textures carry in place of a platform number.</summary>
  public const uint PlatformPs2FourCc = 0x00325350;

  /// <summary>The library stamp GTA San Andreas writes: RenderWare 3.6.0.3, build 0xFFFF.</summary>
  public const uint DefaultLibraryStamp = 0x1803FFFF;

  internal const uint RasterC1555 = 0x0100;
  internal const uint RasterC565 = 0x0200;
  internal const uint RasterC4444 = 0x0300;
  internal const uint RasterLum8 = 0x0400;
  internal const uint RasterC8888 = 0x0500;
  internal const uint RasterC888 = 0x0600;
  internal const uint RasterC555 = 0x0A00;
  internal const uint RasterAutoMipmap = 0x1000;
  internal const uint RasterPal8 = 0x2000;
  internal const uint RasterPal4 = 0x4000;
  internal const uint RasterMipmap = 0x8000;

  /// <summary>D3D format codes: A8R8G8B8, X8R8G8B8, R5G6B5, X1R5G5B5, A1R5G5B5, A4R4G4B4, L8.</summary>
  internal const uint D3DA8R8G8B8 = 21;
  internal const uint D3DX8R8G8B8 = 22;

  /// <summary>The largest decoded picture: 2^28 pixels, 1 GiB of RGBA.</summary>
  internal const long MaxPixels = 1L << 28;

  internal const uint FourCcDxt1 = 0x31545844;
  internal const uint FourCcDxt3 = 0x33545844;
  internal const uint FourCcDxt5 = 0x35545844;

  /// <summary>The dictionary chunk's library stamp.</summary>
  public uint LibraryStamp { get; init; } = DefaultLibraryStamp;

  /// <summary>The dictionary's device id (0 unknown, 1 D3D8, 2 D3D9, 3 GameCube, 6 PS2, 8 Xbox …).</summary>
  public ushort DeviceId { get; init; }

  public IReadOnlyList<TxdTexture> Textures { get; init; } = [];

  /// <summary>The dictionary's extension chunk body, kept as stored.</summary>
  public byte[] Extension { get; init; } = [];

  public TxdFile() { }

  public static TxdFile FromSpan(ReadOnlySpan<byte> data) => TxdReader.FromSpan(data);

  /// <summary>A dictionary chunk whose first child is a struct with a plausible texture count.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 28)
      return null;

    return BinaryPrimitives.ReadUInt32LittleEndian(header) == ChunkTextureDictionary
      && BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == ChunkStruct
      && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) == 4
      && BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) == BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = TxdReader.FromSpan(header);
      if (file.Textures.Count == 0)
        return null;

      var first = file.Textures[0];
      return new(first.Width, first.Height, 32, "RGBA", _Describe(first), file.Textures.Count);
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(TxdFile file) => file.Textures.Count;

  public static RawImage ToRawImage(TxdFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(TxdFile file, int index) {
    if (file.Textures.Count == 0)
      throw new InvalidOperationException("The texture dictionary is empty.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);

    return Decode(file.Textures[index]);
  }

  /// <summary>Wraps any picture as a dictionary of one D3D9 A8R8G8B8 texture: lossless.</summary>
  public static TxdFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 65535 || image.Height is <= 0 or > 65535)
      throw new ArgumentException($"A RenderWare raster is 1 to 65535 pixels on a side, not {image.Width}×{image.Height}.", nameof(image));

    return new() {
      DeviceId = 2,
      Textures = [new TxdTexture {
        Platform = PlatformD3D9, Name = "image", RasterFormat = RasterC8888, FormatOrAlpha = D3DA8R8G8B8,
        Width = image.Width, Height = image.Height, Depth = 32, Compression = 1, Levels = [image.ToBgra32()],
      }],
    };
  }

  /// <summary>The block codec a texture is compressed with, or null when it holds plain texels.</summary>
  internal static BlockCodec? Dxt(TxdTexture texture) => texture.Platform switch {
    PlatformD3D9 when (texture.Compression & 8) != 0 => texture.FormatOrAlpha switch {
      FourCcDxt1 => BlockCodec.Bc1,
      FourCcDxt3 or 0x32545844 => BlockCodec.Bc2,
      FourCcDxt5 or 0x34545844 => BlockCodec.Bc3,
      _ => throw new NotSupportedException($"D3D9 compressed format 0x{texture.FormatOrAlpha:X8} is not decoded (DXT1–5 are)."),
    },
    PlatformD3D8 when texture.Compression != 0 => texture.Compression switch {
      1 => BlockCodec.Bc1,
      2 or 3 => BlockCodec.Bc2,
      4 or 5 => BlockCodec.Bc3,
      _ => throw new InvalidDataException($"D3D8 compression {texture.Compression} is not a DXT number."),
    },
    PlatformXbox when texture.Compression != 0 => texture.Compression switch {
      0x0C => BlockCodec.Bc1,
      0x0E => BlockCodec.Bc2,
      0x0F => BlockCodec.Bc3,
      _ => throw new InvalidDataException($"Xbox compression 0x{texture.Compression:X2} is not a DXT format."),
    },
    _ => null,
  };

  /// <summary>Decodes a texture's largest level to RGBA32.</summary>
  internal static RawImage Decode(TxdTexture texture) {
    if (texture.Platform == PlatformPs2FourCc)
      return TxdPs2.Decode(texture);
    if (texture.Platform == PlatformGameCube)
      return TxdGameCube.Decode(texture);
    if (texture.Platform == PlatformPs2)
      throw new NotSupportedException($"PS2 native texture '{texture.Name}' without the PS2 FOURCC is not decoded.");
    if (texture.Platform is not (PlatformD3D8 or PlatformD3D9 or PlatformXbox))
      throw new NotSupportedException($"RenderWare platform {texture.Platform} (texture '{texture.Name}') is not decoded; D3D8, D3D9, Xbox, PS2 and GameCube are.");
    if (texture.Levels.Count == 0)
      throw new InvalidDataException($"Texture '{texture.Name}' stores no level.");

    int width = texture.Width, height = texture.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"Texture '{texture.Name}' has no area ({width}×{height}).");
    if ((long)width * height > MaxPixels)
      throw new InvalidDataException($"Texture '{texture.Name}' claims {width}×{height} pixels, more than {MaxPixels}.");

    var level = texture.Levels[0];
    if (Dxt(texture) is { } codec) {
      var image = BlockTexture.Decode(codec, level, width, height);

      // librw drops the one-bit alpha of DXT1 where the raster says it has none.
      var opaque = texture.Platform == PlatformXbox ? texture.FormatOrAlpha == 0 : texture.RasterPixelFormat == RasterC565;
      if (codec == BlockCodec.Bc1 && opaque)
        for (var i = 3; i < image.PixelData.Length; i += 4)
          image.PixelData[i] = 255;
      return image;
    }

    var xbox = texture.Platform == PlatformXbox;
    if (texture.IsPal8 || texture.IsPal4)
      return _DecodePalette(texture, level, xbox);

    var bpp = (uint)texture.RasterPixelFormat switch {
      RasterC8888 or RasterC888 => texture.Depth == 24 ? 3 : 4,
      RasterC1555 or RasterC565 or RasterC4444 or RasterC555 => 2,
      RasterLum8 => 1,
      _ => throw new NotSupportedException($"Raster format 0x{texture.RasterFormat:X4} of texture '{texture.Name}' is not decoded."),
    };

    var texels = _Texels(level, width, height, bpp, xbox, texture.Name);
    var rgba = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i)
      _Texel(texture.RasterPixelFormat, texels.AsSpan(i * bpp, bpp), rgba.AsSpan(i * 4, 4));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Row-ordered texels of the largest level: unswizzled on the Xbox, pitch-trimmed elsewhere.</summary>
  private static byte[] _Texels(byte[] level, int width, int height, int bpp, bool xbox, string name) {
    var row = width * bpp;
    if (xbox) {
      var span = _SwizzleSpan(width, height);
      if (span * bpp > level.Length)
        throw new InvalidDataException($"Xbox texture '{name}' needs {span * bpp} bytes but stores {level.Length}.");
      return XboxSwizzle.Unswizzle(level, width, height, bpp);
    }

    if ((long)row * height > level.Length)
      throw new InvalidDataException($"Texture '{name}' needs {(long)row * height} bytes but stores {level.Length}.");

    var pitch = level.Length / height >= row && level.Length % height == 0 ? level.Length / height : row;
    if (pitch == row)
      return level;

    var texels = new byte[row * height];
    for (var y = 0; y < height; ++y)
      level.AsSpan(y * pitch, row).CopyTo(texels.AsSpan(y * row));
    return texels;
  }

  /// <summary>Elements the Z-order addresses of a <paramref name="width"/> × <paramref name="height"/> picture reach.</summary>
  private static long _SwizzleSpan(int width, int height) {
    long span = 1;
    for (long bit = 1; bit < width || bit < height; bit <<= 1) {
      if (bit < width)
        span <<= 1;
      if (bit < height)
        span <<= 1;
    }

    return span;
  }

  private static RawImage _DecodePalette(TxdTexture texture, byte[] level, bool xbox) {
    int width = texture.Width, height = texture.Height;
    var entries = texture.IsPal8 ? 256 : 32;
    var palette = texture.Palette;
    if (palette == null || palette.Length < entries * 4)
      throw new InvalidDataException($"Palettised texture '{texture.Name}' has no {entries}-entry palette.");

    // D3D keeps one index per byte even for PAL4; a level of half the size packs two, low nibble first.
    var count = width * height;
    byte[] indices;
    if (!xbox && texture.IsPal4 && level.Length < count) {
      if ((count + 1) / 2 > level.Length)
        throw new InvalidDataException($"Texture '{texture.Name}' stores too few indices.");

      indices = new byte[count];
      for (var i = 0; i < count; ++i)
        indices[i] = (byte)(level[i >> 1] >> ((i & 1) * 4) & 0xF);
    } else
      indices = _Texels(level, width, height, 1, xbox, texture.Name);

    var rgba = new byte[count * 4];
    for (var i = 0; i < count; ++i) {
      var entry = indices[i] % entries * 4;
      if (xbox) {
        rgba[i * 4] = palette[entry + 2];
        rgba[i * 4 + 1] = palette[entry + 1];
        rgba[i * 4 + 2] = palette[entry];
      } else {
        rgba[i * 4] = palette[entry];
        rgba[i * 4 + 1] = palette[entry + 1];
        rgba[i * 4 + 2] = palette[entry + 2];
      }

      rgba[i * 4 + 3] = palette[entry + 3];
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>One D3D texel: little-endian, B in the low bits, as the <c>C*</c> raster formats are laid out.</summary>
  private static void _Texel(int format, ReadOnlySpan<byte> source, Span<byte> rgba) {
    switch ((uint)format) {
      case RasterC8888 or RasterC888:
        rgba[0] = source[2];
        rgba[1] = source[1];
        rgba[2] = source[0];
        rgba[3] = format == RasterC8888 && source.Length == 4 ? source[3] : (byte)255;
        return;
      case RasterLum8:
        rgba[0] = rgba[1] = rgba[2] = source[0];
        rgba[3] = 255;
        return;
    }

    var v = BinaryPrimitives.ReadUInt16LittleEndian(source);
    switch ((uint)format) {
      case RasterC565:
        rgba[0] = _Expand(v >> 11 & 0x1F, 5);
        rgba[1] = _Expand(v >> 5 & 0x3F, 6);
        rgba[2] = _Expand(v & 0x1F, 5);
        rgba[3] = 255;
        return;
      case RasterC4444:
        rgba[0] = (byte)((v >> 8 & 0xF) * 17);
        rgba[1] = (byte)((v >> 4 & 0xF) * 17);
        rgba[2] = (byte)((v & 0xF) * 17);
        rgba[3] = (byte)((v >> 12 & 0xF) * 17);
        return;
      default: // C1555, C555
        rgba[0] = _Expand(v >> 10 & 0x1F, 5);
        rgba[1] = _Expand(v >> 5 & 0x1F, 5);
        rgba[2] = _Expand(v & 0x1F, 5);
        rgba[3] = format == RasterC555 || (v & 0x8000) != 0 ? (byte)255 : (byte)0;
        return;
    }
  }

  private static byte _Expand(int value, int bits) => (byte)(value << (8 - bits) | value >> (2 * bits - 8));

  private static string _Describe(TxdTexture texture) {
    var platform = texture.Platform switch {
      PlatformD3D8 => "D3D8",
      PlatformD3D9 => "D3D9",
      PlatformXbox => "Xbox",
      PlatformPs2 or PlatformPs2FourCc => "PS2",
      PlatformGameCube => "GameCube",
      _ => $"platform {texture.Platform}",
    };
    if (texture.Platform == PlatformGameCube)
      return $"{platform} {(GxTextureFormat)texture.Compression}";

    try {
      return Dxt(texture) is { } codec ? $"{platform} {codec}" : $"{platform} raster 0x{texture.RasterFormat:X4}";
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return platform;
    }
  }
}
