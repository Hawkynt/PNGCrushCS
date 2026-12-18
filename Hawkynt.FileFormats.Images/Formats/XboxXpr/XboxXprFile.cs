using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.XboxXpr;

/// <summary>An original-Xbox packed resource (<c>.xpr</c>, signature <c>XPR0</c>), read for its textures.</summary>
/// <remarks>
/// <c>XPR0</c>, the total size and the header size, then resource headers until <c>0xFFFFFFFF</c>,
/// padding of 0xAD and the resources' data, each header's offset counted from the end of the
/// header. A texture header carries the NV2A format word and, for a linear texture, a size word.
/// Power-of-two textures are swizzled in Z order; DXT blocks and the <c>LU_IMAGE</c> formats are
/// linear. Vertex, index and push buffers are passed over. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x58, 0x50, 0x52, 0x30])]
public readonly record struct XboxXprFile
  : IImageFormatReader<XboxXprFile>, IImageToRawImage<XboxXprFile>, IImageFromRawImage<XboxXprFile>,
    IImageFormatWriter<XboxXprFile>, IMultiImageFileFormat<XboxXprFile>, IImageInfoReader<XboxXprFile> {

  static string IImageFormatMetadata<XboxXprFile>.PrimaryExtension => ".xpr";
  static string[] IImageFormatMetadata<XboxXprFile>.FileExtensions => [".xpr"];
  static FormatCapability IImageFormatMetadata<XboxXprFile>.Capabilities => FormatCapability.MultiImage;
  static XboxXprFile IImageFormatReader<XboxXprFile>.FromSpan(ReadOnlySpan<byte> data) => XboxXprReader.FromSpan(data);
  static byte[] IImageFormatWriter<XboxXprFile>.ToBytes(XboxXprFile file) => XboxXprWriter.ToBytes(file);

  /// <summary>The textures in resource order.</summary>
  public IReadOnlyList<XboxXprTexture> Textures { get; init; }

  public static int ImageCount(XboxXprFile file) => file.Textures.Count;

  public static RawImage ToRawImage(XboxXprFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(XboxXprFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);
    return XboxXprFormats.Decode(file.Textures[index]);
  }

  /// <summary>The first texture's size and format, from the resource headers alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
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
}
