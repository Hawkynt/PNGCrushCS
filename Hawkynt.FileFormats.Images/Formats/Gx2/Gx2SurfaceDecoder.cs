using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gx2;

/// <summary>Untiles Wii U GX2 surface levels and unpacks the colour formats textures use to RGBA32.</summary>
/// <remarks>
/// Packed formats keep their first-named component in the least significant bits and are stored
/// little-endian, as the Latte GPU reads them (Cemu's texture decoders, MPL-2.0). Formats outside the
/// list below (float, integer, signed and depth formats) are refused by name.
/// </remarks>
public static class Gx2SurfaceDecoder {

  /// <summary>Element geometry of a supported GX2SurfaceFormat: block side (1 or 4) and bits per element.</summary>
  public static (int BlockSize, int BitsPerElement)? Element(uint format) => format switch {
    0x001 or 0x002 => (1, 8),
    0x007 or 0x008 or 0x00A or 0x00B => (1, 16),
    0x019 or 0x01A or 0x41A => (1, 32),
    0x031 or 0x431 or 0x034 => (4, 64),
    0x032 or 0x432 or 0x033 or 0x433 or 0x035 => (4, 128),
    _ => null,
  };

  /// <summary>A name for a GX2SurfaceFormat, for messages and image info.</summary>
  public static string Name(uint format) => format switch {
    0x001 => "R8", 0x002 => "R4G4", 0x007 => "R8G8", 0x008 => "R5G6B5", 0x00A => "R5G5B5A1",
    0x00B => "R4G4B4A4", 0x019 => "R10G10B10A2", 0x01A => "R8G8B8A8", 0x41A => "R8G8B8A8 sRGB",
    0x031 => "BC1", 0x431 => "BC1 sRGB", 0x032 => "BC2", 0x432 => "BC2 sRGB", 0x033 => "BC3",
    0x433 => "BC3 sRGB", 0x034 => "BC4", 0x234 => "BC4 signed", 0x035 => "BC5", 0x235 => "BC5 signed",
    _ => $"format 0x{format:X}",
  };

  /// <summary>The level's dimensions in elements.</summary>
  public static (int Width, int Height) LevelElements(int width, int height, int level, int blockSize)
    => ((Math.Max(1, width >> level) + blockSize - 1) / blockSize, (Math.Max(1, height >> level) + blockSize - 1) / blockSize);

  /// <summary>Untiles one mip level of a surface into linear, slice-major elements.</summary>
  /// <param name="data">The level's tiled bytes.</param>
  /// <param name="format">The GX2SurfaceFormat.</param>
  /// <param name="tileMode">The surface's tile mode.</param>
  /// <param name="swizzle">The surface's swizzle word.</param>
  /// <param name="width">Base level width in pixels.</param>
  /// <param name="height">Base level height in pixels.</param>
  /// <param name="slices">Slices of this level.</param>
  /// <param name="level">The mip level.</param>
  /// <param name="isVolume">Whether the slices are depth.</param>
  /// <param name="isCube">Whether the slices are cube faces.</param>
  public static byte[] UntileLevel(ReadOnlySpan<byte> data, uint format, Gx2TileMode tileMode, uint swizzle, int width, int height, int slices, int level, bool isVolume, bool isCube) {
    var (blockSize, bits) = Element(format) ?? throw new NotSupportedException($"GX2 surface {Name(format)} is not supported.");
    var (elementsX, elementsY) = LevelElements(width, height, level, blockSize);
    var info = Gx2AddrLib.ComputeSurfaceInfo(tileMode, bits, elementsX, elementsY, slices, level, isVolume, isCube);
    if (info.Size > data.Length)
      throw new InvalidDataException($"GX2 {Name(format)} level {level} needs {info.Size} bytes but only {data.Length} are present.");

    var linear = new byte[(long)elementsX * elementsY * slices * (bits / 8)];
    Gx2AddrLib.Untile(data, linear, elementsX, elementsY, slices, info, bits, swizzle);
    return linear;
  }

  /// <summary>Unpacks one slice of linear elements to RGBA32, before component selection.</summary>
  public static byte[] ToRgba(ReadOnlySpan<byte> linear, uint format, int width, int height) {
    var output = new byte[width * height * 4];
    switch (format) {
      case 0x031 or 0x431: Bc1Decoder.DecodeImage(linear, width, height, output); return output;
      case 0x032 or 0x432: Bc2Decoder.DecodeImage(linear, width, height, output); return output;
      case 0x033 or 0x433: Bc3Decoder.DecodeImage(linear, width, height, output); return output;
      case 0x034: Bc4Decoder.DecodeImage(linear, width, height, output); return output;
      case 0x035: Bc5Decoder.DecodeImage(linear, width, height, output); return output;
    }

    for (var i = 0; i < width * height; ++i) {
      var pixel = output.AsSpan(i * 4, 4);
      switch (format) {
        case 0x001:
          _Set(pixel, linear[i], 0, 0, 0xFF);
          break;
        case 0x002:
          _Set(pixel, _Expand4(linear[i]), _Expand4(linear[i] >> 4), 0, 0xFF);
          break;
        case 0x007:
          _Set(pixel, linear[i * 2], linear[i * 2 + 1], 0, 0xFF);
          break;
        case 0x008: {
          var v = BinaryPrimitives.ReadUInt16LittleEndian(linear[(i * 2)..]);
          var g = (v >> 5) & 0x3F;
          _Set(pixel, _Expand5(v), (g << 2) | (g >> 4), _Expand5(v >> 11), 0xFF);
          break;
        }
        case 0x00A: {
          var v = BinaryPrimitives.ReadUInt16LittleEndian(linear[(i * 2)..]);
          _Set(pixel, _Expand5(v), _Expand5(v >> 5), _Expand5(v >> 10), (v >> 15) * 0xFF);
          break;
        }
        case 0x00B: {
          var v = BinaryPrimitives.ReadUInt16LittleEndian(linear[(i * 2)..]);
          _Set(pixel, _Expand4(v), _Expand4(v >> 4), _Expand4(v >> 8), _Expand4(v >> 12));
          break;
        }
        case 0x019: {
          var v = BinaryPrimitives.ReadUInt32LittleEndian(linear[(i * 4)..]);
          _Set(pixel, _Reduce10(v), _Reduce10(v >> 10), _Reduce10(v >> 20), (int)(v >> 30) * 0x55);
          break;
        }
        case 0x01A or 0x41A:
          linear.Slice(i * 4, 4).CopyTo(pixel);
          break;
        default:
          throw new NotSupportedException($"GX2 surface {Name(format)} is not supported.");
      }
    }

    return output;
  }

  /// <summary>Applies GX2 component selectors (0-3 a channel, 4 zero, 5 one) to RGBA32 in place.</summary>
  public static void ApplyComponentSelectors(Span<byte> rgba, ReadOnlySpan<byte> selectors) {
    if (selectors.Length < 4 || (selectors[0] == 0 && selectors[1] == 1 && selectors[2] == 2 && selectors[3] == 3))
      return;

    Span<byte> source = stackalloc byte[4];
    for (var i = 0; i + 4 <= rgba.Length; i += 4) {
      rgba.Slice(i, 4).CopyTo(source);
      for (var c = 0; c < 4; ++c)
        rgba[i + c] = selectors[c] switch {
          < 4 => source[selectors[c]],
          4 => 0,
          _ => 0xFF,
        };
    }
  }

  private static void _Set(Span<byte> pixel, int r, int g, int b, int a) {
    pixel[0] = (byte)r;
    pixel[1] = (byte)g;
    pixel[2] = (byte)b;
    pixel[3] = (byte)a;
  }

  private static byte _Expand4(int value) => (byte)((value & 0xF) * 0x11);

  private static byte _Expand5(int value) {
    value &= 0x1F;
    return (byte)((value << 3) | (value >> 2));
  }

  private static byte _Reduce10(uint value) => (byte)(((value & 0x3FF) * 255 + 511) / 1023);
}
