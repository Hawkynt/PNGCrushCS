using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;
using FileFormat.WebP;

namespace FileFormat.Source2Texture;

/// <summary>How the mip levels of a VTEX texture are compressed (<c>COMPRESSED_MIP_SIZE</c> extra data).</summary>
public enum Source2MipCompression {
  None = 0,
  Lz4 = 1,
  Zstd = 2,
}

/// <summary>
/// A Source 2 compiled texture (<c>.vtex_c</c>; Dota 2, CS2, Half-Life: Alyx …): a resource file whose
/// DATA block holds the VTEX header, followed by the texel data, smallest mip level first.
/// </summary>
/// <remarks>
/// Converted from ValveResourceFormat (MIT): the resource header and block table, the VTEX header
/// with its extra data (display rect, LZ4/Zstandard compressed mip sizes), the level-size arithmetic
/// and every texel format the library decodes. Every slice of the largest level — a cubemap face, an
/// array layer or a volume slice — is one image. Read-only, as the issue scopes it. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(900)]
public readonly record struct Source2TextureFile :
  IImageFormatReader<Source2TextureFile>, IImageToRawImage<Source2TextureFile>,
  IMultiImageFileFormat<Source2TextureFile>, IImageInfoReader<Source2TextureFile> {

  static string IImageFormatMetadata<Source2TextureFile>.PrimaryExtension => ".vtex_c";
  static string[] IImageFormatMetadata<Source2TextureFile>.FileExtensions => [".vtex_c"];
  static Source2TextureFile IImageFormatReader<Source2TextureFile>.FromSpan(ReadOnlySpan<byte> data) => Source2TextureReader.FromSpan(data);
  static FormatCapability IImageFormatMetadata<Source2TextureFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary><c>VTexFlags.CUBE_TEXTURE</c>.</summary>
  public const ushort FlagCube = 1 << 4;

  /// <summary><c>VTexFlags.VOLUME_TEXTURE</c>.</summary>
  public const ushort FlagVolume = 1 << 5;

  /// <summary><c>VTexFlags.TEXTURE_ARRAY</c>.</summary>
  public const ushort FlagArray = 1 << 6;

  /// <summary>The resource version from the file header (0 for the legacy texture header).</summary>
  public ushort ResourceVersion { get; init; }

  /// <summary>The resource's block types in table order (RERL, REDI, RED2, NTRO, DATA …).</summary>
  public IReadOnlyList<string> BlockTypes { get; init; }

  /// <summary>The VTEX header version: 1, or 0 for the legacy header.</summary>
  public ushort TextureVersion { get; init; }

  /// <summary><c>VTexFlags</c>: clamp hints, no-LOD, cube, volume, array, panorama options.</summary>
  public ushort Flags { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Slices of a volume or layers of an array; 1 (or 0) for a plain texture.</summary>
  public int Depth { get; init; }

  public Source2TextureFormat Format { get; init; }
  public int MipCount { get; init; }

  /// <summary>The visible part of the largest level from the metadata extra data; 0 when none.</summary>
  public int DisplayWidth { get; init; }

  /// <summary>The visible part of the largest level from the metadata extra data; 0 when none.</summary>
  public int DisplayHeight { get; init; }

  public Source2MipCompression MipCompression { get; init; }

  /// <summary>Stored bytes per mip level (index 0 = largest) when the levels are compressed.</summary>
  public int[]? CompressedMipSizes { get; init; }

  /// <summary>Everything after the DATA block: the mip levels, smallest first, or an embedded PNG/JPEG/WebP.</summary>
  public byte[] Data { get; init; }

  public Source2TextureFile() {
    this.BlockTypes = [];
    this.Data = [];
  }

  /// <summary>The width ValveResourceFormat shows: the display rect when it is set and usable.</summary>
  public int ActualWidth => this.DisplayWidth > 0 && (this.DisplayWidth != 1 || this.Width == 4) ? this.DisplayWidth : this.Width;

  /// <summary>The height ValveResourceFormat shows: the display rect when it is set and usable.</summary>
  public int ActualHeight => this.DisplayHeight > 0 && (this.DisplayHeight != 1 || this.Height == 4) ? this.DisplayHeight : this.Height;

  public bool IsCube => (this.Flags & FlagCube) != 0;
  public bool IsVolume => (this.Flags & FlagVolume) != 0;

  /// <summary>Whether the data is an embedded JPEG, PNG or WebP file rather than texels.</summary>
  public bool IsEmbeddedImage => this.Format is Source2TextureFormat.JpegRgba8888 or Source2TextureFormat.JpegDxt5
    or Source2TextureFormat.PngRgba8888 or Source2TextureFormat.PngDxt5
    or Source2TextureFormat.WebPRgba8888 or Source2TextureFormat.WebPDxt5;

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.Length < Source2TextureReader.ResourceHeaderSize
    ? null
    : Source2TextureReader.LooksLikeTexture(header);

  public static Source2TextureFile FromSpan(ReadOnlySpan<byte> data) => Source2TextureReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!Source2TextureReader.LooksLikeTexture(header))
      return null;

    var file = Source2TextureReader.FromSpan(header);
    return new(file.ActualWidth, file.ActualHeight, 32, "RGBA", file.Format.ToString(), ImageCount(file));
  }

  /// <summary>Slices of the largest level: six faces per cube layer, the depth of a volume or array.</summary>
  public static int ImageCount(Source2TextureFile file) {
    if (file.IsEmbeddedImage)
      return 1;

    return Math.Max(1, file.Depth) * (file.IsCube ? 6 : 1);
  }

  public static RawImage ToRawImage(Source2TextureFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(Source2TextureFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    if (file.IsEmbeddedImage)
      return _DecodeEmbedded(file);

    var level = ReadLevel(file, 0);
    var slices = ImageCount(file);
    var sliceSize = level.Length / slices;
    var slice = level.AsSpan(sliceSize * index, sliceSize);
    var image = _Decode(file.Format, slice, file.Width, file.Height);
    return _Crop(image, file.ActualWidth, file.ActualHeight);
  }

  /// <summary>Uncompressed bytes of one mip level, ValveResourceFormat's <c>CalculateBufferSizeForMipLevel</c>.</summary>
  public static long LevelSize(Source2TextureFile file, int level) {
    long width = Math.Max(1, file.Width >> level);
    long height = Math.Max(1, file.Height >> level);
    long depth = file.IsVolume ? Math.Max(1, file.Depth >> level) : file.Depth;
    if (depth == 0)
      depth = 1;
    if (file.IsCube)
      depth *= 6;

    var bytes = BytesPerBlock(file.Format);
    if (!IsBlockCompressed(file.Format))
      return width * height * depth * bytes;

    width = (width + 3) & ~3L;
    height = (height + 3) & ~3L;
    if (depth is < 4 and > 1)
      depth = 4;

    return (width * height >> 4) * depth * bytes;
  }

  /// <summary>Where a level's stored bytes begin: levels are stored from the smallest up.</summary>
  /// <exception cref="InvalidDataException">The levels do not fit the stored data.</exception>
  public static long LevelOffset(Source2TextureFile file, int level) {
    if (file.IsEmbeddedImage)
      return 0;

    long offset = 0;
    for (var j = file.MipCount - 1; j > level; --j)
      offset += StoredLevelSize(file, j);

    if (offset + StoredLevelSize(file, level) > file.Data.Length)
      throw new InvalidDataException($"The VTEX mip chain needs {offset + StoredLevelSize(file, level)} bytes but only {file.Data.Length} are stored.");
    return offset;
  }

  /// <summary>Bytes a level occupies in the file: its compressed size when that is smaller.</summary>
  public static long StoredLevelSize(Source2TextureFile file, int level) {
    var size = LevelSize(file, level);
    return file.CompressedMipSizes is { } sizes && sizes[level] < size ? sizes[level] : size;
  }

  /// <summary>The uncompressed bytes of a level.</summary>
  public static byte[] ReadLevel(Source2TextureFile file, int level) {
    var offset = LevelOffset(file, level);
    var size = LevelSize(file, level);
    if (size > Array.MaxLength)
      throw new InvalidDataException($"VTEX mip level size {size} is too large.");

    var stored = StoredLevelSize(file, level);
    var source = file.Data.AsSpan((int)offset, (int)stored);
    if (stored == size)
      return source.ToArray();
    if (file.MipCompression == Source2MipCompression.None)
      throw new InvalidDataException("A VTEX level is stored shorter than its size but the levels are not compressed.");

    // LZ4 cannot expand a byte past 255; a level claiming more is refused before anything is allocated.
    var limit = file.MipCompression == Source2MipCompression.Lz4 ? 255L : 4096L;
    if (size > stored * limit + 64)
      throw new InvalidDataException($"A VTEX level of {stored} compressed bytes cannot expand to {size}.");

    return file.MipCompression == Source2MipCompression.Lz4
      ? Lz4Block.Unpack(source, (int)size)
      : ZstdCodec.Decompress(source, (int)size);
  }

  internal static bool IsBlockCompressed(Source2TextureFormat format) => format is Source2TextureFormat.Dxt1 or Source2TextureFormat.Dxt5
    or Source2TextureFormat.Bc6H or Source2TextureFormat.Bc7 or Source2TextureFormat.Etc2 or Source2TextureFormat.Etc2Eac
    or Source2TextureFormat.R11Eac or Source2TextureFormat.RG11Eac or Source2TextureFormat.Ati1N or Source2TextureFormat.Ati2N;

  /// <summary>ValveResourceFormat's <c>BlockSize</c>: bytes per block or per texel; 1 for formats it does not size.</summary>
  internal static int BytesPerBlock(Source2TextureFormat format) => format switch {
    Source2TextureFormat.Dxt1 => 8,
    Source2TextureFormat.Dxt5 => 16,
    Source2TextureFormat.Rgba8888 => 4,
    Source2TextureFormat.R16 => 2,
    Source2TextureFormat.RG1616 => 4,
    Source2TextureFormat.Rgba16161616 => 8,
    Source2TextureFormat.R16F => 2,
    Source2TextureFormat.RG1616F => 4,
    Source2TextureFormat.Rgba16161616F => 8,
    Source2TextureFormat.R32F => 4,
    Source2TextureFormat.RG3232F => 8,
    Source2TextureFormat.Rgb323232F => 12,
    Source2TextureFormat.Rgba32323232F => 16,
    Source2TextureFormat.Bc6H => 16,
    Source2TextureFormat.Bc7 => 16,
    Source2TextureFormat.IA88 => 2,
    Source2TextureFormat.Etc2 => 8,
    Source2TextureFormat.Etc2Eac => 16,
    Source2TextureFormat.R11Eac => 8,
    Source2TextureFormat.RG11Eac => 16,
    Source2TextureFormat.Bgra8888 => 4,
    Source2TextureFormat.Ati1N => 8,
    Source2TextureFormat.Ati2N => 16,
    Source2TextureFormat.R32UInt => 4,
    _ => 1,
  };

  private static RawImage _Decode(Source2TextureFormat format, ReadOnlySpan<byte> data, int width, int height) {
    var count = width * height;
    switch (format) {
      case Source2TextureFormat.Dxt1: {
        // ValveResourceFormat decodes DXT1 without its one-bit alpha.
        var image = BlockTexture.Decode(BlockCodec.Bc1, data, width, height);
        for (var i = 3; i < image.PixelData.Length; i += 4)
          image.PixelData[i] = 255;
        return image;
      }
      case Source2TextureFormat.Dxt5: return BlockTexture.Decode(BlockCodec.Bc3, data, width, height);
      case Source2TextureFormat.Ati1N: {
        // Shown as grey like R11_EAC, the one channel copied into green and blue.
        var image = BlockTexture.Decode(BlockCodec.Bc4, data, width, height);
        for (var i = 0; i < image.PixelData.Length; i += 4)
          image.PixelData[i + 1] = image.PixelData[i + 2] = image.PixelData[i];
        return image;
      }
      case Source2TextureFormat.Ati2N: return BlockTexture.Decode(BlockCodec.Bc5, data, width, height);
      case Source2TextureFormat.Bc6H: return BlockTexture.Decode(BlockCodec.Bc6HUnsigned, data, width, height);
      case Source2TextureFormat.Bc7: return BlockTexture.Decode(BlockCodec.Bc7, data, width, height);
      case Source2TextureFormat.Etc2: return BlockTexture.Decode(BlockCodec.Etc2Rgb, data, width, height);
      case Source2TextureFormat.Etc2Eac: return BlockTexture.Decode(BlockCodec.Etc2Rgba, data, width, height);
      case Source2TextureFormat.RG11Eac: return BlockTexture.Decode(BlockCodec.EacRg11, data, width, height);
      case Source2TextureFormat.R11Eac: {
        // Shown as grey, the red channel copied into green and blue.
        var image = BlockTexture.Decode(BlockCodec.EacR11, data, width, height);
        for (var i = 0; i < image.PixelData.Length; i += 4)
          image.PixelData[i + 1] = image.PixelData[i + 2] = image.PixelData[i];
        return image;
      }
    }

    var texel = BytesPerBlock(format);
    if ((long)count * texel > data.Length)
      throw new InvalidDataException($"A {width}×{height} {format} slice needs {(long)count * texel} bytes but only {data.Length} are stored.");

    switch (format) {
      case Source2TextureFormat.I8:
        return _Image(width, height, PixelFormat.Gray8, data[..count].ToArray());
      case Source2TextureFormat.IA88:
        return _Image(width, height, PixelFormat.GrayAlpha16, data[..(count * 2)].ToArray());
      case Source2TextureFormat.Rgba8888:
        return _Image(width, height, PixelFormat.Rgba32, data[..(count * 4)].ToArray());
      case Source2TextureFormat.Bgra8888:
        return _Image(width, height, PixelFormat.Bgra32, data[..(count * 4)].ToArray());
      case Source2TextureFormat.R8Unorm: {
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i)
          rgb[i * 3] = data[i];
        return _Image(width, height, PixelFormat.Rgb24, rgb);
      }
      case Source2TextureFormat.R32UInt: {
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i)
          rgb[i * 3] = (byte)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]), byte.MaxValue);
        return _Image(width, height, PixelFormat.Rgb24, rgb);
      }
      case Source2TextureFormat.R16 or Source2TextureFormat.RG1616: {
        var channels = texel / 2;
        var rgb = new byte[count * 6];
        for (var i = 0; i < count; ++i)
        for (var c = 0; c < channels; ++c)
          BinaryPrimitives.WriteUInt16BigEndian(rgb.AsSpan(i * 6 + c * 2), BinaryPrimitives.ReadUInt16LittleEndian(data[((i * channels + c) * 2)..]));
        return _Image(width, height, PixelFormat.Rgb48, rgb);
      }
      case Source2TextureFormat.Rgba16161616: {
        var rgba = new byte[count * 8];
        for (var i = 0; i < count * 4; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 2), BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]));
        return _Image(width, height, PixelFormat.Rgba64, rgba);
      }
      case Source2TextureFormat.R16F or Source2TextureFormat.RG1616F:
        return _Widen(width, height, data, texel / 2, 2, PixelFormat.RgbF16);
      case Source2TextureFormat.Rgba16161616F:
        return _Image(width, height, PixelFormat.RgbaF16, data[..(count * 8)].ToArray());
      case Source2TextureFormat.R32F or Source2TextureFormat.RG3232F:
        return _Widen(width, height, data, texel / 4, 4, PixelFormat.RgbF32);
      case Source2TextureFormat.Rgb323232F:
        return _Image(width, height, PixelFormat.RgbF32, data[..(count * 12)].ToArray());
      case Source2TextureFormat.Rgba32323232F:
        return _Image(width, height, PixelFormat.RgbaF32, data[..(count * 16)].ToArray());
      default:
        throw new NotSupportedException($"VTEX format {format} is not decoded (ValveResourceFormat does not decode A8 either).");
    }
  }

  /// <summary>
  /// JPEG runs to the end of the file; PNG to its IEND chunk; WebP for its RIFF size — the lengths
  /// ValveResourceFormat reads.
  /// </summary>
  private static RawImage _DecodeEmbedded(Source2TextureFile file) {
    var data = file.Data.AsSpan();
    switch (file.Format) {
      case Source2TextureFormat.PngRgba8888 or Source2TextureFormat.PngDxt5: {
        if (!data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
          throw new InvalidDataException("The VTEX texture says PNG but its data is not a PNG file.");

        long size = 8;
        while (true) {
          if (size + 8 > data.Length)
            throw new InvalidDataException("The embedded PNG has no IEND chunk.");

          var length = BinaryPrimitives.ReadUInt32BigEndian(data[(int)size..]);
          var type = data.Slice((int)size + 4, 4);
          size += 12L + length;
          if (type.SequenceEqual("IEND"u8))
            break;
        }

        return PngFile.ToRawImage(PngReader.FromSpan(data[..(int)Math.Min(size, data.Length)]));
      }
      case Source2TextureFormat.WebPRgba8888 or Source2TextureFormat.WebPDxt5: {
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data[8..].StartsWith("WEBP"u8))
          throw new InvalidDataException("The VTEX texture says WebP but its data is not a WebP file.");

        var size = 8L + BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        return WebPFile.ToRawImage(WebPReader.FromSpan(data[..(int)Math.Min(size, data.Length)]));
      }
      default:
        return JpegFile.ToRawImage(JpegReader.FromSpan(data));
    }
  }

  private static RawImage _Image(int width, int height, PixelFormat format, byte[] data)
    => new() { Width = width, Height = height, Format = format, PixelData = data };

  /// <summary>Copies one- or two-channel float texels into three-channel ones, the missing channels zero.</summary>
  private static RawImage _Widen(int width, int height, ReadOnlySpan<byte> data, int channels, int sampleBytes, PixelFormat target) {
    var count = width * height;
    var output = new byte[count * 3 * sampleBytes];
    for (var i = 0; i < count; ++i)
      data.Slice(i * channels * sampleBytes, channels * sampleBytes).CopyTo(output.AsSpan(i * 3 * sampleBytes));
    return _Image(width, height, target, output);
  }

  /// <summary>Keeps the top-left display rect of a decoded level.</summary>
  private static RawImage _Crop(RawImage image, int width, int height) {
    if (width >= image.Width && height >= image.Height)
      return image;

    var bpp = image.PixelData.Length / (image.Width * image.Height);
    var output = new byte[width * height * bpp];
    for (var y = 0; y < height; ++y)
      image.PixelData.AsSpan(y * image.Width * bpp, width * bpp).CopyTo(output.AsSpan(y * width * bpp));
    return _Image(width, height, image.Format, output);
  }
}
