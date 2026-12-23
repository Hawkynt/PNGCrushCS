using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.BRenderPix;

/// <summary>The pixel types a BRender pixelmap file can carry that this reader decodes.</summary>
/// <remarks>Values are BRender's <c>BR_PMT_*</c> enumeration as written to the file.</remarks>
public enum BRenderPixelType : byte {
  /// <summary><c>BR_PMT_INDEX_8</c>: one palette index a pixel.</summary>
  Index8 = 3,
  /// <summary><c>BR_PMT_RGB_555</c>: a big-endian word, red in bits 14-10.</summary>
  Rgb555 = 4,
  /// <summary><c>BR_PMT_RGB_565</c>: a big-endian word, red in bits 15-11.</summary>
  Rgb565 = 5,
  /// <summary><c>BR_PMT_RGB_888</c>: red, green, blue bytes.</summary>
  Rgb888 = 6,
  /// <summary><c>BR_PMT_RGBX_888</c>: a pad byte, then red, green, blue.</summary>
  Rgbx888 = 7,
  /// <summary><c>BR_PMT_RGBA_8888</c>: alpha, red, green, blue.</summary>
  Rgba8888 = 8,
  /// <summary><c>BR_PMT_ALPHA_8</c>: one opacity byte a pixel.</summary>
  Alpha8 = 13,
  /// <summary><c>BR_PMT_BGR_555</c>: a big-endian word, blue in bits 14-10.</summary>
  Bgr555 = 17,
  /// <summary><c>BR_PMT_RGBA_4444</c>: a big-endian word, alpha, red, green, blue nibbles from the top.</summary>
  Rgba4444 = 18,
}

/// <summary>One pixelmap of a BRender file, its pixels as they are stored.</summary>
/// <param name="Identifier">The name the pixelmap was saved under.</param>
/// <param name="Type">How the pixels are stored.</param>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows.</param>
/// <param name="OriginX">The horizontal origin BRender keeps with the pixelmap.</param>
/// <param name="OriginY">The vertical origin.</param>
/// <param name="Pixels">Rows from the top, packed, each element in the file's big-endian order.</param>
/// <param name="Palette">RGB triplets of an attached colour map, or null when none is attached.</param>
public sealed record BRenderPixelmap(
  string Identifier, BRenderPixelType Type, int Width, int Height, int OriginX, int OriginY, byte[] Pixels, byte[]? Palette);

/// <summary>A BRender pixelmap file (<c>.pix</c>; palettes and shade tables use the same layout) from Argonaut's 3D engine.</summary>
/// <remarks>
/// Big-endian chunks: a FILE_INFO chunk naming the file a pixelmap file, then for every pixelmap a
/// header chunk, optionally a nested colour map pixelmap attached with ADD_MAP, a PIXELS block and an
/// END chunk. Every pixelmap is one image. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x00, 0x00, 0x00, 0x12, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x02])]
public readonly record struct BRenderPixFile
  : IImageFormatReader<BRenderPixFile>, IImageToRawImage<BRenderPixFile>, IImageFromRawImage<BRenderPixFile>,
    IImageFormatWriter<BRenderPixFile>, IMultiImageFileFormat<BRenderPixFile>, IImageInfoReader<BRenderPixFile> {

  static string IImageFormatMetadata<BRenderPixFile>.PrimaryExtension => ".pix";
  static string[] IImageFormatMetadata<BRenderPixFile>.FileExtensions => [".pix"];
  static FormatCapability IImageFormatMetadata<BRenderPixFile>.Capabilities => FormatCapability.MultiImage;
  static BRenderPixFile IImageFormatReader<BRenderPixFile>.FromSpan(ReadOnlySpan<byte> data) => BRenderPixReader.FromSpan(data);
  static BRenderPixFile IImageFormatReader<BRenderPixFile>.FromFile(FileInfo file) => BRenderPixReader.FromFile(file);
  static byte[] IImageFormatWriter<BRenderPixFile>.ToBytes(BRenderPixFile file) => BRenderPixWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<BRenderPixFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))])
  ];

  /// <summary>The pixelmaps in file order; colour maps attached to one are not listed separately.</summary>
  public IReadOnlyList<BRenderPixelmap> Pixelmaps { get; init; }

  public static int ImageCount(BRenderPixFile file) => file.Pixelmaps.Count;

  public static RawImage ToRawImage(BRenderPixFile file) => ToRawImage(file, 0);

  /// <summary>One pixelmap: indexed pixels keep their index, every other type becomes RGB or RGBA.</summary>
  /// <remarks>An indexed pixelmap with no colour map of its own is shown through BRender's <c>std.pal</c>.</remarks>
  public static RawImage ToRawImage(BRenderPixFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Pixelmaps.Count);

    var map = file.Pixelmaps[index];
    var count = map.Width * map.Height;
    var source = map.Pixels;
    switch (map.Type) {
      case BRenderPixelType.Index8: {
        var palette = map.Palette ?? BRenderStdPalette.ToRgb();
        return new() {
          Width = map.Width, Height = map.Height, Format = PixelFormat.Indexed8,
          PixelData = source.AsSpan(0, count).ToArray(), Palette = palette[..], PaletteCount = palette.Length / 3,
        };
      }
      case BRenderPixelType.Alpha8:
        return new() { Width = map.Width, Height = map.Height, Format = PixelFormat.Gray8, PixelData = source.AsSpan(0, count).ToArray() };
      case BRenderPixelType.Rgba8888 or BRenderPixelType.Rgba4444: {
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; ++i) {
          byte a, r, g, b;
          if (map.Type == BRenderPixelType.Rgba8888) {
            (a, r, g, b) = (source[i * 4], source[i * 4 + 1], source[i * 4 + 2], source[i * 4 + 3]);
          } else {
            var word = source[i * 2] << 8 | source[i * 2 + 1];
            (a, r, g, b) = ((byte)((word >> 12) * 17), (byte)((word >> 8 & 15) * 17), (byte)((word >> 4 & 15) * 17), (byte)((word & 15) * 17));
          }

          rgba[i * 4] = r;
          rgba[i * 4 + 1] = g;
          rgba[i * 4 + 2] = b;
          rgba[i * 4 + 3] = a;
        }

        return new() { Width = map.Width, Height = map.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
      }
      default: {
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i) {
          var (r, g, b) = _ReadRgb(map.Type, source, i);
          rgb[i * 3] = r;
          rgb[i * 3 + 1] = g;
          rgb[i * 3 + 2] = b;
        }

        return new() { Width = map.Width, Height = map.Height, Format = PixelFormat.Rgb24, PixelData = rgb };
      }
    }
  }

  private static (byte R, byte G, byte B) _ReadRgb(BRenderPixelType type, byte[] source, int i) {
    switch (type) {
      case BRenderPixelType.Rgb888:
        return (source[i * 3], source[i * 3 + 1], source[i * 3 + 2]);
      case BRenderPixelType.Rgbx888:
        return (source[i * 4 + 1], source[i * 4 + 2], source[i * 4 + 3]);
    }

    var word = source[i * 2] << 8 | source[i * 2 + 1];
    return type switch {
      BRenderPixelType.Rgb555 => (_Expand5(word >> 10), _Expand5(word >> 5), _Expand5(word)),
      BRenderPixelType.Bgr555 => (_Expand5(word), _Expand5(word >> 5), _Expand5(word >> 10)),
      BRenderPixelType.Rgb565 => (_Expand5(word >> 11), _Expand6(word >> 5), _Expand5(word)),
      _ => throw new InvalidDataException($"BRender pixel type {type} is not a colour type."),
    };
  }

  private static byte _Expand5(int value) {
    value &= 31;
    return (byte)(value << 3 | value >> 2);
  }

  private static byte _Expand6(int value) {
    value &= 63;
    return (byte)(value << 2 | value >> 4);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var first = BRenderPixReader.ReadFirstHeader(header);
    if (first is not { } h)
      return null;

    var (bits, mode) = h.Type switch {
      BRenderPixelType.Index8 => (8, "Indexed8"),
      BRenderPixelType.Alpha8 => (8, "Alpha8"),
      BRenderPixelType.Rgb555 or BRenderPixelType.Bgr555 => (16, "RGB555"),
      BRenderPixelType.Rgb565 => (16, "RGB565"),
      BRenderPixelType.Rgba4444 => (16, "RGBA4444"),
      BRenderPixelType.Rgb888 => (24, "RGB888"),
      BRenderPixelType.Rgbx888 => (32, "RGBX888"),
      _ => (32, "RGBA8888"),
    };
    return new(h.Width, h.Height, bits, mode, "None");
  }

  /// <summary>An indexed picture keeps its palette as an attached colour map; anything else is stored as RGB, or as RGBA when it has transparency.</summary>
  public static BRenderPixFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(image), "BRender pixelmap dimensions must fit in unsigned 16-bit words.");

    BRenderPixelmap map;
    if (image is { Format: PixelFormat.Indexed8, Palette: { Length: >= 3 } palette, AlphaTable: null }) {
      var entries = Math.Clamp(image.PaletteCount > 0 ? image.PaletteCount : palette.Length / 3, 1, 256);
      var rgb = new byte[256 * 3];
      palette.AsSpan(0, Math.Min(palette.Length, entries * 3)).CopyTo(rgb);
      map = new("image", BRenderPixelType.Index8, image.Width, image.Height, 0, 0, image.PixelData.AsSpan(0, image.Width * image.Height).ToArray(), rgb);
    } else if (image.HasAlpha) {
      var rgba = image.ToRgba32();
      var argb = new byte[rgba.Length];
      for (var i = 0; i < rgba.Length; i += 4) {
        argb[i] = rgba[i + 3];
        argb[i + 1] = rgba[i];
        argb[i + 2] = rgba[i + 1];
        argb[i + 3] = rgba[i + 2];
      }

      map = new("image", BRenderPixelType.Rgba8888, image.Width, image.Height, 0, 0, argb, null);
    } else {
      map = new("image", BRenderPixelType.Rgb888, image.Width, image.Height, 0, 0, image.ToRgb24()[..], null);
    }

    return new() { Pixelmaps = [map] };
  }
}
