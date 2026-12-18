using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Core;

namespace FileFormat.GodotTexture;

/// <summary>Sizes and decodes of the <see cref="GodotImageFormat"/> values.</summary>
/// <remarks>
/// Byte counts follow <c>Image::_get_dst_image_size</c> for the largest level: the size rounded up to
/// the format's block, times the bytes per texel, shifted for the half-byte and ASTC formats. Texel
/// layouts follow <c>Image::_get_color_at_ofs</c>: little-endian words, RGBA4444 with red in the top
/// nibble, RGB565 with red in the top five bits. Godot 3's RGBA5551 keeps alpha in bit 0.
/// </remarks>
internal static class GodotImageFormats {

  /// <summary>Maps a Godot 3 <c>Image::Format</c> value onto <see cref="GodotImageFormat"/>.</summary>
  public static GodotImageFormat FromGodot3(int value) => value switch {
    >= 0 and <= 6 => (GodotImageFormat)value,
    7 => GodotImageFormat.Rgba5551,
    >= 8 and <= 24 => (GodotImageFormat)value,
    25 => GodotImageFormat.Pvrtc2,
    26 => GodotImageFormat.Pvrtc2A,
    27 => GodotImageFormat.Pvrtc4,
    28 => GodotImageFormat.Pvrtc4A,
    >= 29 and <= 36 => (GodotImageFormat)(value - 4),
    _ => throw new InvalidDataException($"Godot 3 image format {value} does not exist."),
  };

  /// <summary>Maps <see cref="GodotImageFormat"/> back onto a Godot 3 value.</summary>
  public static int ToGodot3(GodotImageFormat format) => format switch {
    <= GodotImageFormat.RGBA4444 => (int)format,
    GodotImageFormat.Rgba5551 => 7,
    >= GodotImageFormat.RF and <= GodotImageFormat.BptcRgbfu => (int)format,
    GodotImageFormat.Pvrtc2 => 25,
    GodotImageFormat.Pvrtc2A => 26,
    GodotImageFormat.Pvrtc4 => 27,
    GodotImageFormat.Pvrtc4A => 28,
    >= GodotImageFormat.Etc and <= GodotImageFormat.Etc2Rgb8A1 => (int)format + 4,
    _ => throw new InvalidDataException($"Godot 3 has no image format {format}."),
  };

  /// <summary>Whether <paramref name="value"/> is a Godot 4 format.</summary>
  public static bool IsGodot4(int value) => value is >= 0 and <= (int)GodotImageFormat.Astc6x6Hdr;

  /// <summary>Bytes per texel of the uncompressed formats; 0 for block formats.</summary>
  public static int TexelBytes(GodotImageFormat format) => format switch {
    GodotImageFormat.L8 or GodotImageFormat.R8 => 1,
    GodotImageFormat.LA8 or GodotImageFormat.RG8 or GodotImageFormat.RGBA4444 or GodotImageFormat.RGB565
      or GodotImageFormat.Rgba5551 or GodotImageFormat.RH or GodotImageFormat.R16 or GodotImageFormat.R16I => 2,
    GodotImageFormat.RGB8 => 3,
    GodotImageFormat.RGBA8 or GodotImageFormat.RF or GodotImageFormat.RGH or GodotImageFormat.RGBE9995
      or GodotImageFormat.RG16 or GodotImageFormat.RG16I => 4,
    GodotImageFormat.RGBH or GodotImageFormat.RGB16 or GodotImageFormat.RGB16I => 6,
    GodotImageFormat.RGF or GodotImageFormat.RGBAH or GodotImageFormat.RGBA16 or GodotImageFormat.RGBA16I => 8,
    GodotImageFormat.RGBF => 12,
    GodotImageFormat.RGBAF => 16,
    _ => 0,
  };

  /// <summary>The block codec and ASTC footprint of a block format, or null for an uncompressed one.</summary>
  public static (BlockCodec Codec, int Width, int Height)? Block(GodotImageFormat format) => format switch {
    GodotImageFormat.Dxt1 => (BlockCodec.Bc1, 4, 4),
    GodotImageFormat.Dxt3 => (BlockCodec.Bc2, 4, 4),
    GodotImageFormat.Dxt5 or GodotImageFormat.Dxt5RaAsRg => (BlockCodec.Bc3, 4, 4),
    GodotImageFormat.RgtcR => (BlockCodec.Bc4, 4, 4),
    GodotImageFormat.RgtcRG => (BlockCodec.Bc5, 4, 4),
    GodotImageFormat.BptcRgba => (BlockCodec.Bc7, 4, 4),
    GodotImageFormat.BptcRgbf => (BlockCodec.Bc6HSigned, 4, 4),
    GodotImageFormat.BptcRgbfu => (BlockCodec.Bc6HUnsigned, 4, 4),
    GodotImageFormat.Etc => (BlockCodec.Etc1, 4, 4),
    GodotImageFormat.Etc2R11 or GodotImageFormat.Etc2R11S => (BlockCodec.EacR11, 4, 4),
    GodotImageFormat.Etc2RG11 or GodotImageFormat.Etc2RG11S => (BlockCodec.EacRg11, 4, 4),
    GodotImageFormat.Etc2Rgb8 => (BlockCodec.Etc2Rgb, 4, 4),
    GodotImageFormat.Etc2Rgba8 or GodotImageFormat.Etc2RaAsRg => (BlockCodec.Etc2Rgba, 4, 4),
    GodotImageFormat.Etc2Rgb8A1 => (BlockCodec.Etc2RgbA1, 4, 4),
    GodotImageFormat.Astc4x4 or GodotImageFormat.Astc4x4Hdr => (BlockCodec.Astc, 4, 4),
    GodotImageFormat.Astc6x6 or GodotImageFormat.Astc6x6Hdr => (BlockCodec.Astc, 6, 6),
    GodotImageFormat.Astc8x8 or GodotImageFormat.Astc8x8Hdr => (BlockCodec.Astc, 8, 8),
    GodotImageFormat.Pvrtc2 or GodotImageFormat.Pvrtc2A => (BlockCodec.Pvrtc2Bpp, 8, 4),
    GodotImageFormat.Pvrtc4 or GodotImageFormat.Pvrtc4A => (BlockCodec.Pvrtc4Bpp, 4, 4),
    _ => null,
  };

  /// <summary>Bytes the largest level of a <paramref name="width"/> × <paramref name="height"/> picture occupies.</summary>
  public static long LevelBytes(GodotImageFormat format, int width, int height) {
    if (Block(format) is { } block)
      return BlockTexture.ByteCount(block.Codec, width, height, block.Width, block.Height);

    var texel = TexelBytes(format);
    if (texel == 0)
      throw new InvalidDataException($"Godot image format {format} has no size.");

    return (long)width * height * texel;
  }

  /// <summary>Decodes the largest level of a raw <c>DATA_FORMAT_IMAGE</c> payload.</summary>
  public static RawImage Decode(GodotImageFormat format, ReadOnlySpan<byte> data, int width, int height) {
    switch (format) {
      case GodotImageFormat.Etc2R11S or GodotImageFormat.Etc2RG11S:
        throw new NotSupportedException($"Godot {format} (signed EAC) is not decoded.");
      case GodotImageFormat.Astc4x4Hdr or GodotImageFormat.Astc6x6Hdr or GodotImageFormat.Astc8x8Hdr:
        throw new NotSupportedException($"Godot {format} (ASTC HDR) is not decoded.");
      case GodotImageFormat.R16I or GodotImageFormat.RG16I or GodotImageFormat.RGB16I or GodotImageFormat.RGBA16I:
        throw new NotSupportedException($"Godot {format} (unnormalised integer texels) is not decoded.");
    }

    var needed = LevelBytes(format, width, height);
    if (needed > data.Length)
      throw new InvalidDataException($"A {width}×{height} {format} level needs {needed} bytes but only {data.Length} are stored.");

    if (Block(format) is { } block) {
      var image = BlockTexture.Decode(block.Codec, data, width, height, block.Width, block.Height);
      if (format is GodotImageFormat.Dxt5RaAsRg or GodotImageFormat.Etc2RaAsRg)
        BlockTexture.RaToRg(image.PixelData);
      return image;
    }

    var count = width * height;
    data = data[..(int)needed];
    switch (format) {
      case GodotImageFormat.L8:
        return _Image(width, height, PixelFormat.Gray8, data.ToArray());
      case GodotImageFormat.LA8:
        return _Image(width, height, PixelFormat.GrayAlpha16, data.ToArray());
      case GodotImageFormat.RGB8:
        return _Image(width, height, PixelFormat.Rgb24, data.ToArray());
      case GodotImageFormat.RGBA8:
        return _Image(width, height, PixelFormat.Rgba32, data.ToArray());
      case GodotImageFormat.R8 or GodotImageFormat.RG8: {
        var stride = format == GodotImageFormat.R8 ? 1 : 2;
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i)
          data.Slice(i * stride, stride).CopyTo(rgb.AsSpan(i * 3));
        return _Image(width, height, PixelFormat.Rgb24, rgb);
      }
      case GodotImageFormat.RGBA4444 or GodotImageFormat.RGB565 or GodotImageFormat.Rgba5551: {
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; ++i)
          _Packed16(format, BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]), rgba.AsSpan(i * 4, 4));
        return _Image(width, height, PixelFormat.Rgba32, rgba);
      }
      case GodotImageFormat.RF or GodotImageFormat.RGF:
        return _Widen(width, height, data, format == GodotImageFormat.RF ? 1 : 2, 4, PixelFormat.RgbF32);
      case GodotImageFormat.RGBF:
        return _Image(width, height, PixelFormat.RgbF32, data.ToArray());
      case GodotImageFormat.RGBAF:
        return _Image(width, height, PixelFormat.RgbaF32, data.ToArray());
      case GodotImageFormat.RH or GodotImageFormat.RGH:
        return _Widen(width, height, data, format == GodotImageFormat.RH ? 1 : 2, 2, PixelFormat.RgbF16);
      case GodotImageFormat.RGBH:
        return _Image(width, height, PixelFormat.RgbF16, data.ToArray());
      case GodotImageFormat.RGBAH:
        return _Image(width, height, PixelFormat.RgbaF16, data.ToArray());
      case GodotImageFormat.RGBE9995: {
        var rgb = new byte[count * 12];
        for (var i = 0; i < count; ++i) {
          var word = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
          var scale = MathF.Pow(2f, (word >> 27) - 15f - 9f);
          BinaryPrimitives.WriteSingleLittleEndian(rgb.AsSpan(i * 12), (word & 0x1FF) * scale);
          BinaryPrimitives.WriteSingleLittleEndian(rgb.AsSpan(i * 12 + 4), (word >> 9 & 0x1FF) * scale);
          BinaryPrimitives.WriteSingleLittleEndian(rgb.AsSpan(i * 12 + 8), (word >> 18 & 0x1FF) * scale);
        }

        return _Image(width, height, PixelFormat.RgbF32, rgb);
      }
      case GodotImageFormat.R16 or GodotImageFormat.RG16 or GodotImageFormat.RGB16: {
        var channels = TexelBytes(format) / 2;
        var rgb = new byte[count * 6];
        for (var i = 0; i < count; ++i)
        for (var c = 0; c < channels; ++c)
          BinaryPrimitives.WriteUInt16BigEndian(rgb.AsSpan(i * 6 + c * 2), BinaryPrimitives.ReadUInt16LittleEndian(data[((i * channels + c) * 2)..]));
        return _Image(width, height, PixelFormat.Rgb48, rgb);
      }
      case GodotImageFormat.RGBA16: {
        var rgba = new byte[count * 8];
        for (var i = 0; i < count * 4; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 2), BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]));
        return _Image(width, height, PixelFormat.Rgba64, rgba);
      }
      default:
        throw new NotSupportedException($"Godot image format {format} is not decoded.");
    }
  }

  /// <summary>
  /// Converts a decoded PNG or WebP payload to the header's format the way <c>Image::convert</c>
  /// does: Rec. 709 luminance for L8/LA8, dropped channels for R8/RG8/RGB8.
  /// </summary>
  public static RawImage ConvertTo(RawImage image, GodotImageFormat format) {
    if (format is not (GodotImageFormat.L8 or GodotImageFormat.LA8 or GodotImageFormat.R8 or GodotImageFormat.RG8 or GodotImageFormat.RGB8))
      return image;

    var rgba = image.ToRgba32();
    var count = image.Width * image.Height;
    switch (format) {
      case GodotImageFormat.L8 or GodotImageFormat.LA8: {
        var alpha = format == GodotImageFormat.LA8;
        var gray = new byte[count * (alpha ? 2 : 1)];
        for (var i = 0; i < count; ++i) {
          var at = i * 4;
          var luminance = (byte)((13938u * rgba[at] + 46869u * rgba[at + 1] + 4729u * rgba[at + 2] + 32768u) >> 16);
          if (alpha) {
            gray[i * 2] = luminance;
            gray[i * 2 + 1] = rgba[at + 3];
          } else
            gray[i] = luminance;
        }

        return _Image(image.Width, image.Height, alpha ? PixelFormat.GrayAlpha16 : PixelFormat.Gray8, gray);
      }
      default: {
        var keep = format switch { GodotImageFormat.R8 => 1, GodotImageFormat.RG8 => 2, _ => 3 };
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i)
        for (var c = 0; c < keep; ++c)
          rgb[i * 3 + c] = rgba[i * 4 + c];
        return _Image(image.Width, image.Height, PixelFormat.Rgb24, rgb);
      }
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

  private static void _Packed16(GodotImageFormat format, ushort value, Span<byte> rgba) {
    switch (format) {
      case GodotImageFormat.RGBA4444:
        rgba[0] = (byte)((value >> 12 & 0xF) * 17);
        rgba[1] = (byte)((value >> 8 & 0xF) * 17);
        rgba[2] = (byte)((value >> 4 & 0xF) * 17);
        rgba[3] = (byte)((value & 0xF) * 17);
        return;
      case GodotImageFormat.RGB565:
        rgba[0] = _Expand(value >> 11 & 0x1F, 5);
        rgba[1] = _Expand(value >> 5 & 0x3F, 6);
        rgba[2] = _Expand(value & 0x1F, 5);
        rgba[3] = 255;
        return;
      default:
        rgba[0] = _Expand(value >> 11 & 0x1F, 5);
        rgba[1] = _Expand(value >> 6 & 0x1F, 5);
        rgba[2] = _Expand(value >> 1 & 0x1F, 5);
        rgba[3] = (value & 1) != 0 ? (byte)255 : (byte)0;
        return;
    }
  }

  private static byte _Expand(int value, int bits) => (byte)(value << (8 - bits) | value >> (2 * bits - 8));
}
