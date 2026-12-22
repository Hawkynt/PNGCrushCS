using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.XboxXpr;

/// <summary>The NV2A colour formats an XPR0 texture can carry, as xboxdevwiki lists them.</summary>
internal static class XboxXprFormats {

  public const int A1R5G5B5 = 0x02;
  public const int X1R5G5B5 = 0x03;
  public const int A4R4G4B4 = 0x04;
  public const int R5G6B5 = 0x05;
  public const int A8R8G8B8 = 0x06;
  public const int X8R8G8B8 = 0x07;
  public const int P8 = 0x0B;
  public const int Dxt1 = 0x0C;
  public const int Dxt3 = 0x0E;
  public const int Dxt5 = 0x0F;
  public const int LinearR5G6B5 = 0x11;
  public const int LinearA8R8G8B8 = 0x12;
  public const int A8 = 0x19;
  public const int LinearX8R8G8B8 = 0x1E;
  public const int A8B8G8R8 = 0x3A;
  public const int LinearA8B8G8R8 = 0x3F;

  /// <summary>Bytes a pixel, or for block formats the bytes of a 4x4 block as a negative number; 0 for a format not supported.</summary>
  public static int BytesPerPixel(int format) => format switch {
    A1R5G5B5 or X1R5G5B5 or A4R4G4B4 or R5G6B5 or LinearR5G6B5 => 2,
    A8R8G8B8 or X8R8G8B8 or LinearA8R8G8B8 or LinearX8R8G8B8 or A8B8G8R8 or LinearA8B8G8R8 => 4,
    P8 or A8 => 1,
    Dxt1 => -8,
    Dxt3 or Dxt5 => -16,
    _ => 0,
  };

  public static bool IsLinear(int format) => format is LinearR5G6B5 or LinearA8R8G8B8 or LinearX8R8G8B8 or LinearA8B8G8R8;

  public static bool IsBlock(int format) => format is Dxt1 or Dxt3 or Dxt5;

  /// <summary>Bytes the top mip-map occupies.</summary>
  public static long TopLevelSize(XboxXprTexture texture) {
    var bpp = BytesPerPixel(texture.ColorFormat);
    if (bpp < 0)
      return (long)Math.Max(1, (texture.Width + 3) / 4) * Math.Max(1, (texture.Height + 3) / 4) * -bpp;

    return IsLinear(texture.ColorFormat)
      ? (long)texture.Pitch * (texture.Height - 1) + (long)texture.Width * bpp
      : (long)texture.Width * texture.Height * bpp;
  }

  public static RawImage Decode(XboxXprTexture texture) {
    var format = texture.ColorFormat;
    var width = texture.Width;
    var height = texture.Height;
    var bpp = BytesPerPixel(format);
    if (bpp == 0)
      throw new NotSupportedException($"XPR texture format 0x{format:X2} is not supported.");

    if (texture.Data.Length < TopLevelSize(texture))
      throw new InvalidDataException("XPR texture data is shorter than its top mip-map.");

    if (IsBlock(format)) {
      // DXT data is stored as linear 4x4 blocks, never swizzled.
      var rgba = new byte[width * height * 4];
      switch (format) {
        case Dxt1: Bc1Decoder.DecodeImage(texture.Data, width, height, rgba); break;
        case Dxt3: Bc2Decoder.DecodeImage(texture.Data, width, height, rgba); break;
        default: Bc3Decoder.DecodeImage(texture.Data, width, height, rgba); break;
      }

      return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
    }

    byte[] pixels;
    if (IsLinear(format)) {
      pixels = new byte[width * height * bpp];
      for (var y = 0; y < height; ++y)
        texture.Data.AsSpan(y * texture.Pitch, width * bpp).CopyTo(pixels.AsSpan(y * width * bpp));
    } else
      pixels = XboxSwizzle.Unswizzle(texture.Data, width, height, bpp);

    var bgra = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i) {
      var px = bgra.AsSpan(i * 4, 4);
      switch (format) {
        case A8R8G8B8 or LinearA8R8G8B8:
          pixels.AsSpan(i * 4, 4).CopyTo(px);
          break;
        case X8R8G8B8 or LinearX8R8G8B8:
          pixels.AsSpan(i * 4, 3).CopyTo(px);
          px[3] = 255;
          break;
        case A8B8G8R8 or LinearA8B8G8R8:
          (px[0], px[1], px[2], px[3]) = (pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4], pixels[i * 4 + 3]);
          break;
        case A8:
          // Alpha only, drawn white as the console's texture combiners see it.
          (px[0], px[1], px[2], px[3]) = ((byte)255, (byte)255, (byte)255, pixels[i]);
          break;
        case P8: {
          var palette = texture.Palette ?? throw new InvalidDataException("XPR P8 texture has no palette resource.");
          var at = pixels[i] * 4;
          if (at + 4 <= palette.Length)
            palette.AsSpan(at, 4).CopyTo(px);
          break;
        }
        default:
          _Write16(format, BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(i * 2)), px);
          break;
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = bgra };
  }

  private static void _Write16(int format, ushort value, Span<byte> bgra) {
    static byte Five(int v) => (byte)(v << 3 | v >> 2);
    switch (format) {
      case A4R4G4B4:
        bgra[0] = (byte)((value & 0xF) * 17);
        bgra[1] = (byte)((value >> 4 & 0xF) * 17);
        bgra[2] = (byte)((value >> 8 & 0xF) * 17);
        bgra[3] = (byte)((value >> 12) * 17);
        break;
      case R5G6B5 or LinearR5G6B5:
        bgra[0] = Five(value & 0x1F);
        bgra[1] = (byte)((value >> 5 & 0x3F) << 2 | (value >> 5 & 0x3F) >> 4);
        bgra[2] = Five(value >> 11);
        bgra[3] = 255;
        break;
      default:
        bgra[0] = Five(value & 0x1F);
        bgra[1] = Five(value >> 5 & 0x1F);
        bgra[2] = Five(value >> 10 & 0x1F);
        bgra[3] = format == A1R5G5B5 && (value & 0x8000) == 0 ? (byte)0 : (byte)255;
        break;
    }
  }
}
