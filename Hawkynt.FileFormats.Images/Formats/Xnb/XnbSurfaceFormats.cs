using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Core;

namespace FileFormat.Xnb;

/// <summary>Sizes and decodes of the <see cref="XnbSurfaceFormat"/> values.</summary>
/// <remarks>
/// Packed formats are little-endian words named from the low bits up, as XNA's packed vectors are:
/// Bgr565 keeps blue in bits 0–4 and red in 11–15, Bgra5551 alpha in bit 15, Bgra4444 alpha in the
/// top nibble, Rgba1010102 red in bits 0–9. <see cref="XnbSurfaceFormat.Color"/> is R, G, B, A bytes.
/// </remarks>
internal static class XnbSurfaceFormats {

  public static (BlockCodec Codec, int Width, int Height)? Block(XnbSurfaceFormat format) => format switch {
    XnbSurfaceFormat.Dxt1 or XnbSurfaceFormat.Dxt1SRgb or XnbSurfaceFormat.Dxt1a => (BlockCodec.Bc1, 4, 4),
    XnbSurfaceFormat.Dxt3 or XnbSurfaceFormat.Dxt3SRgb => (BlockCodec.Bc2, 4, 4),
    XnbSurfaceFormat.Dxt5 or XnbSurfaceFormat.Dxt5SRgb => (BlockCodec.Bc3, 4, 4),
    XnbSurfaceFormat.RgbPvrtc2Bpp or XnbSurfaceFormat.RgbaPvrtc2Bpp => (BlockCodec.Pvrtc2Bpp, 8, 4),
    XnbSurfaceFormat.RgbPvrtc4Bpp or XnbSurfaceFormat.RgbaPvrtc4Bpp => (BlockCodec.Pvrtc4Bpp, 4, 4),
    XnbSurfaceFormat.RgbEtc1 => (BlockCodec.Etc1, 4, 4),
    XnbSurfaceFormat.Rgb8Etc2 or XnbSurfaceFormat.Srgb8Etc2 => (BlockCodec.Etc2Rgb, 4, 4),
    XnbSurfaceFormat.Rgb8A1Etc2 or XnbSurfaceFormat.Srgb8A1Etc2 => (BlockCodec.Etc2RgbA1, 4, 4),
    XnbSurfaceFormat.Rgba8Etc2 or XnbSurfaceFormat.SRgb8A8Etc2 => (BlockCodec.Etc2Rgba, 4, 4),
    XnbSurfaceFormat.Astc4X4Rgba => (BlockCodec.Astc, 4, 4),
    XnbSurfaceFormat.Astc5X5Rgba => (BlockCodec.Astc, 5, 5),
    XnbSurfaceFormat.Astc6X6Rgba => (BlockCodec.Astc, 6, 6),
    XnbSurfaceFormat.Astc8X8Rgba => (BlockCodec.Astc, 8, 8),
    XnbSurfaceFormat.Astc10X10Rgba => (BlockCodec.Astc, 10, 10),
    XnbSurfaceFormat.Astc12X12Rgba => (BlockCodec.Astc, 12, 12),
    _ => null,
  };

  /// <summary>Bytes per texel of the uncompressed formats; 0 for block formats and unknown values.</summary>
  public static int TexelBytes(XnbSurfaceFormat format) => format switch {
    XnbSurfaceFormat.Alpha8 => 1,
    XnbSurfaceFormat.Bgr565 or XnbSurfaceFormat.Bgra5551 or XnbSurfaceFormat.Bgra4444 or XnbSurfaceFormat.NormalizedByte2
      or XnbSurfaceFormat.HalfSingle => 2,
    XnbSurfaceFormat.Color or XnbSurfaceFormat.ColorSRgb or XnbSurfaceFormat.NormalizedByte4 or XnbSurfaceFormat.Rgba1010102
      or XnbSurfaceFormat.Rg32 or XnbSurfaceFormat.Single or XnbSurfaceFormat.HalfVector2 or XnbSurfaceFormat.Bgr32
      or XnbSurfaceFormat.Bgra32 or XnbSurfaceFormat.Bgr32SRgb or XnbSurfaceFormat.Bgra32SRgb => 4,
    XnbSurfaceFormat.Rgba64 or XnbSurfaceFormat.Vector2 or XnbSurfaceFormat.HalfVector4 or XnbSurfaceFormat.HdrBlendable => 8,
    XnbSurfaceFormat.Vector4 => 16,
    _ => 0,
  };

  /// <summary>Whether the value is one XNA or MonoGame defines.</summary>
  public static bool IsKnown(XnbSurfaceFormat format) => Block(format) != null || TexelBytes(format) != 0
    || format is XnbSurfaceFormat.RgbaAtcExplicitAlpha or XnbSurfaceFormat.RgbaAtcInterpolatedAlpha;

  /// <summary>Bytes one level of <paramref name="width"/> × <paramref name="height"/> texels needs.</summary>
  public static long LevelBytes(XnbSurfaceFormat format, int width, int height) {
    if (Block(format) is { } block)
      return BlockTexture.ByteCount(block.Codec, width, height, block.Width, block.Height);

    var texel = TexelBytes(format);
    return texel == 0
      ? throw new NotSupportedException($"XNB surface format {format} is not decoded (ATC is refused).")
      : (long)width * height * texel;
  }

  public static RawImage Decode(XnbSurfaceFormat format, ReadOnlySpan<byte> data, int width, int height) {
    if (format is XnbSurfaceFormat.NormalizedByte2 or XnbSurfaceFormat.NormalizedByte4)
      throw new NotSupportedException($"XNB surface format {format} (signed normalised bytes) is not decoded.");

    var needed = LevelBytes(format, width, height);
    if (needed > data.Length)
      throw new InvalidDataException($"A {width}×{height} {format} level needs {needed} bytes but only {data.Length} are stored.");

    if (Block(format) is { } block)
      return BlockTexture.Decode(block.Codec, data, width, height, block.Width, block.Height);

    var count = width * height;
    data = data[..(int)needed];
    switch (format) {
      case XnbSurfaceFormat.Color or XnbSurfaceFormat.ColorSRgb:
        return _Image(width, height, PixelFormat.Rgba32, data.ToArray());
      case XnbSurfaceFormat.Bgra32 or XnbSurfaceFormat.Bgra32SRgb:
        return _Image(width, height, PixelFormat.Bgra32, data.ToArray());
      case XnbSurfaceFormat.Bgr32 or XnbSurfaceFormat.Bgr32SRgb: {
        var bgra = data.ToArray();
        for (var i = 3; i < bgra.Length; i += 4)
          bgra[i] = 255;
        return _Image(width, height, PixelFormat.Bgra32, bgra);
      }
      case XnbSurfaceFormat.Alpha8: {
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; ++i)
          rgba[i * 4 + 3] = data[i];
        return _Image(width, height, PixelFormat.Rgba32, rgba);
      }
      case XnbSurfaceFormat.Bgr565 or XnbSurfaceFormat.Bgra5551 or XnbSurfaceFormat.Bgra4444: {
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; ++i)
          _Packed16(format, BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]), rgba.AsSpan(i * 4, 4));
        return _Image(width, height, PixelFormat.Rgba32, rgba);
      }
      case XnbSurfaceFormat.Rgba1010102:
        return _Image(width, height, PixelFormat.Rgb30, data.ToArray());
      case XnbSurfaceFormat.Rg32: {
        var rgb = new byte[count * 6];
        for (var i = 0; i < count; ++i) {
          BinaryPrimitives.WriteUInt16BigEndian(rgb.AsSpan(i * 6), BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 4)..]));
          BinaryPrimitives.WriteUInt16BigEndian(rgb.AsSpan(i * 6 + 2), BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 4 + 2)..]));
        }

        return _Image(width, height, PixelFormat.Rgb48, rgb);
      }
      case XnbSurfaceFormat.Rgba64: {
        var rgba = new byte[count * 8];
        for (var i = 0; i < count * 4; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 2), BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]));
        return _Image(width, height, PixelFormat.Rgba64, rgba);
      }
      case XnbSurfaceFormat.Single or XnbSurfaceFormat.Vector2:
        return _Widen(width, height, data, format == XnbSurfaceFormat.Single ? 1 : 2, 4, PixelFormat.RgbF32);
      case XnbSurfaceFormat.Vector4:
        return _Image(width, height, PixelFormat.RgbaF32, data.ToArray());
      case XnbSurfaceFormat.HalfSingle or XnbSurfaceFormat.HalfVector2:
        return _Widen(width, height, data, format == XnbSurfaceFormat.HalfSingle ? 1 : 2, 2, PixelFormat.RgbF16);
      default: // HalfVector4, HdrBlendable (HalfVector4 on Windows)
        return _Image(width, height, PixelFormat.RgbaF16, data.ToArray());
    }
  }

  private static RawImage _Image(int width, int height, PixelFormat format, byte[] data)
    => new() { Width = width, Height = height, Format = format, PixelData = data };

  private static RawImage _Widen(int width, int height, ReadOnlySpan<byte> data, int channels, int sampleBytes, PixelFormat target) {
    var count = width * height;
    var output = new byte[count * 3 * sampleBytes];
    for (var i = 0; i < count; ++i)
      data.Slice(i * channels * sampleBytes, channels * sampleBytes).CopyTo(output.AsSpan(i * 3 * sampleBytes));
    return _Image(width, height, target, output);
  }

  private static void _Packed16(XnbSurfaceFormat format, ushort value, Span<byte> rgba) {
    switch (format) {
      case XnbSurfaceFormat.Bgr565:
        rgba[0] = _Expand(value >> 11 & 0x1F, 5);
        rgba[1] = _Expand(value >> 5 & 0x3F, 6);
        rgba[2] = _Expand(value & 0x1F, 5);
        rgba[3] = 255;
        return;
      case XnbSurfaceFormat.Bgra5551:
        rgba[0] = _Expand(value >> 10 & 0x1F, 5);
        rgba[1] = _Expand(value >> 5 & 0x1F, 5);
        rgba[2] = _Expand(value & 0x1F, 5);
        rgba[3] = (value & 0x8000) != 0 ? (byte)255 : (byte)0;
        return;
      default:
        rgba[0] = (byte)((value >> 8 & 0xF) * 17);
        rgba[1] = (byte)((value >> 4 & 0xF) * 17);
        rgba[2] = (byte)((value & 0xF) * 17);
        rgba[3] = (byte)((value >> 12 & 0xF) * 17);
        return;
    }
  }

  private static byte _Expand(int value, int bits) => (byte)(value << (8 - bits) | value >> (2 * bits - 8));

  /// <summary>Encodes RGBA32 as XNA <see cref="XnbSurfaceFormat.Color"/>: the same bytes.</summary>
  public static byte[] EncodeColor(RawImage image) => image.ToRgba32().AsSpan().ToArray();
}
