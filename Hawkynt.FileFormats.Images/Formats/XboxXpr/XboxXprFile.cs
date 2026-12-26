using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.XboxXpr;

/// <summary>An Xbox packed resource (<c>.xpr</c>): <c>XPR0</c> of the original Xbox or <c>XPR2</c> of the Xbox 360, read for its textures.</summary>
/// <remarks>
/// <c>XPR0</c>, the total size and the header size, then resource headers until <c>0xFFFFFFFF</c>,
/// padding of 0xAD and the resources' data, each header's offset counted from the end of the
/// header. A texture header carries the NV2A format word and, for a linear texture, a size word.
/// Power-of-two textures are swizzled in Z order; DXT blocks and the <c>LU_IMAGE</c> formats are
/// linear. Vertex, index and push buffers are passed over.
/// <c>XPR2</c> is big-endian: a resource table whose <c>TX2D</c> entries point at a D3D texture
/// header with the Xenos fetch constant; the data is endian-swapped and tiled. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x58, 0x50, 0x52, 0x30])]
[FormatMagicBytes([0x58, 0x50, 0x52, 0x32])]
public readonly record struct XboxXprFile
  : IImageFormatReader<XboxXprFile>, IImageToRawImage<XboxXprFile>, IImageFromRawImage<XboxXprFile>,
    IImageFormatWriter<XboxXprFile>, IMultiImageFileFormat<XboxXprFile>, IImageInfoReader<XboxXprFile> {

  static string IImageFormatMetadata<XboxXprFile>.PrimaryExtension => ".xpr";
  static string[] IImageFormatMetadata<XboxXprFile>.FileExtensions => [".xpr"];
  static FormatCapability IImageFormatMetadata<XboxXprFile>.Capabilities => FormatCapability.MultiImage;
  static XboxXprFile IImageFormatReader<XboxXprFile>.FromSpan(ReadOnlySpan<byte> data) => XboxXprReader.FromSpan(data);
  static byte[] IImageFormatWriter<XboxXprFile>.ToBytes(XboxXprFile file) => XboxXprWriter.ToBytes(file);

  /// <summary>The XPR0 textures in resource order.</summary>
  public IReadOnlyList<XboxXprTexture> Textures { get; init; } = [];

  /// <summary>The XPR2 (Xbox 360) textures in resource order; a file has either these or <see cref="Textures"/>.</summary>
  public IReadOnlyList<XenosTexture> Xbox360Textures { get; init; } = [];

  public XboxXprFile() { }

  public static int ImageCount(XboxXprFile file) => (file.Textures?.Count ?? 0) + (file.Xbox360Textures?.Count ?? 0);

  public static RawImage ToRawImage(XboxXprFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(XboxXprFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var classic = file.Textures?.Count ?? 0;
    return index < classic ? XboxXprFormats.Decode(file.Textures![index]) : XenosFormats.Decode(file.Xbox360Textures[index - classic]);
  }

  /// <summary>The first texture's size and format, from the resource headers alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length >= 16 && header.StartsWith("XPR2"u8))
      return _ReadXenosInfo(header);

    if (header.Length < 16 || !header.StartsWith("XPR0"u8))
      return null;

    var count = 0;
    XboxXprTexture? first = null;
    for (var at = 12; at + 4 <= header.Length;) {
      var common = BinaryPrimitives.ReadUInt32LittleEndian(header[at..]);
      if (common == 0xFFFFFFFF)
        break;

      if (common == 0x80000000) {
        if (at + 8 > header.Length)
          break;

        at += 8 + (int)Math.Min(int.MaxValue - 8 - at, BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 4)..]));
        continue;
      }

      var type = (common >> 16) & 7;
      if (type == 4) {
        if (at + 20 > header.Length)
          break;

        ++count;
        first ??= new() {
          Format = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 12)..]),
          Size = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 16)..]),
        };
      }

      at += type switch { 2 => 24, 4 or 5 => 20, 6 or 7 => int.MaxValue / 2, _ => 12 };
    }

    if (first == null)
      return null;

    var format = first.ColorFormat;
    var bytes = XboxXprFormats.BytesPerPixel(format);
    return new(first.Width, first.Height, bytes < 0 ? -bytes / 2 : bytes * 8, $"0x{format:X2}",
      XboxXprFormats.IsBlock(format) ? "DXT" : "None", count);
  }

  /// <summary>One A8R8G8B8 texture: swizzled where both sides are powers of two, otherwise linear with a 64-byte-aligned pitch.</summary>
  public static XboxXprFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (width, height) = (image.Width, image.Height);
    if (width is < 1 or > 4096 || height is < 1 or > 4096)
      throw new ArgumentOutOfRangeException(nameof(image), "XPR textures are 1 to 4096 pixels a side.");

    var bgra = image.ToBgra32();
    // Dimensionality 2, colour border, DMA channel A.
    const uint COMMON_BITS = 0x29 | 1 << 16;
    if (int.IsPow2(width) && int.IsPow2(height))
      return new() {
        Textures = [new() {
          Format = COMMON_BITS | (uint)XboxXprFormats.A8R8G8B8 << 8 | (uint)int.Log2(width) << 20 | (uint)int.Log2(height) << 24,
          Data = XboxSwizzle.Swizzle(bgra, width, height, 4),
        }],
      };

    var pitch = (width * 4 + 63) / 64 * 64;
    var data = new byte[pitch * height];
    for (var y = 0; y < height; ++y)
      bgra.AsSpan(y * width * 4, width * 4).CopyTo(data.AsSpan(y * pitch));

    return new() {
      Textures = [new() {
        Format = COMMON_BITS | (uint)XboxXprFormats.LinearA8R8G8B8 << 8,
        Size = (uint)(width - 1) | (uint)(height - 1) << 12 | (uint)(pitch / 64 - 1) << 24,
        Data = data,
      }],
    };
  }

  private static ImageInfo? _ReadXenosInfo(ReadOnlySpan<byte> data) {
    var headerSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var count = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    var header = data[12..(int)Math.Min(data.Length, 12L + headerSize)];
    if (XboxXprReader.Xpr2EntryStride(header, count) is not { } stride)
      return null;

    XenosTexture? first = null;
    var textures = 0;
    for (var i = 0; i < (int)Math.Min(count, (uint)((header.Length - 4) / stride)); ++i) {
      var entry = header.Slice(4 + i * stride, stride);
      if (!entry.StartsWith("TX2D"u8))
        continue;

      ++textures;
      var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
      if (first != null || offset > header.Length || header.Length - offset < 52)
        continue;

      var fetch = new uint[6];
      for (var w = 0; w < 6; ++w)
        fetch[w] = BinaryPrimitives.ReadUInt32BigEndian(header[((int)offset + 28 + 4 * w)..]);

      first = new() { FetchConstant = fetch };
    }

    if (first == null)
      return null;

    var (bytes, side, _) = XenosFormats.Layout(first.Format);
    return new(first.Width, first.Height, side == 4 ? bytes / 2 : bytes * 8, XenosFormats.Name(first.Format),
      side == 4 ? "Block" : "None", textures);
  }

  /// <summary>One Xbox 360 texture in an XPR2: 8_8_8_8 tiled, stored A, R, G, B (endian 8in32, destination selection Z, Y, X, W), as D3D lays out its A8R8G8B8.</summary>
  public static XboxXprFile FromRawImageXbox360(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (width, height) = (image.Width, image.Height);
    if (width is < 1 or > 8192 || height is < 1 or > 8192)
      throw new ArgumentOutOfRangeException(nameof(image), "Xbox 360 textures are 1 to 8192 pixels a side.");

    // After the 8in32 swap an element reads B, G, R, A from its low byte: BGRA32 as it is.
    var tiled = XenosTiling.Tile(image.ToBgra32(), width, height, 4);
    XenosFormats.SwapEndian(tiled, 2);
    var pitch = XenosTiling.Align(width);
    return new() {
      Xbox360Textures = [new() {
        Name = "Texture",
        FetchConstant = [
          2u | (uint)(pitch / 32) << 22 | 1u << 31,
          XenosFormats.K8888 | 2u << 6,
          (uint)(width - 1) | (uint)(height - 1) << 13,
          (uint)XenosFormats.SWIZZLE_ZYXW << 1,
          0,
          1u << 9,
        ],
        Data = tiled,
      }],
    };
  }
}
