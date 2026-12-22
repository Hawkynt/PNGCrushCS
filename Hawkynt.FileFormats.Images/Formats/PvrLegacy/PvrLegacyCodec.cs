using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.PvrLegacy;

/// <summary>Sizes and decodes the texel data of legacy PVR textures.</summary>
internal static class PvrLegacyCodec {

  /// <summary>Whether the pixel type is decoded here.</summary>
  public static bool IsSupported(PvrLegacyPixelType type) => _BitsPerPixel(type) > 0;

  /// <summary>Why a pixel type that is not decoded is refused.</summary>
  public static string RefusalReason(byte type) => (PvrLegacyPixelType)type switch {
    PvrLegacyPixelType.GlPvrtcII4 or PvrLegacyPixelType.GlPvrtcII2 => $"PVRTC-II (pixel type 0x{type:X2}) is a different block format from PVRTC and is not decoded",
    PvrLegacyPixelType.MglRgb888 or PvrLegacyPixelType.MglArgb8888 or PvrLegacyPixelType.MglArgb8332
      => $"the byte order of the MGL 24/32-bit type 0x{type:X2} is not settled by any source or sample",
    PvrLegacyPixelType.Mgl1Bpp => "the MGL 1-bit type 0x09 is not decoded",
    PvrLegacyPixelType.MglVy1uy0 or PvrLegacyPixelType.MglY1vy0u => $"the MGL YUV type 0x{type:X2} is not decoded",
    _ when type is >= 0x25 and <= 0x35 or >= 0x40 => $"the Direct3D/DXGI/OpenVG pixel type 0x{type:X2} is not decoded",
    _ => $"pixel type 0x{type:X2} is not a legacy PVR pixel type",
  };

  /// <summary>Bits a texel, or nought for a type not decoded here.</summary>
  private static int _BitsPerPixel(PvrLegacyPixelType type) => type switch {
    PvrLegacyPixelType.MglArgb4444 or PvrLegacyPixelType.MglArgb1555 or PvrLegacyPixelType.MglRgb565 or PvrLegacyPixelType.MglRgb555
      or PvrLegacyPixelType.MglAi88 or PvrLegacyPixelType.GlRgba4444 or PvrLegacyPixelType.GlRgba5551 or PvrLegacyPixelType.GlRgb565
      or PvrLegacyPixelType.GlRgb555 or PvrLegacyPixelType.GlAi88 => 16,
    PvrLegacyPixelType.MglI8 or PvrLegacyPixelType.GlI8 or PvrLegacyPixelType.GlA8 => 8,
    PvrLegacyPixelType.GlRgb888 => 24,
    PvrLegacyPixelType.GlRgba8888 or PvrLegacyPixelType.GlBgra8888 => 32,
    PvrLegacyPixelType.MglPvrtc2 or PvrLegacyPixelType.GlPvrtc2 => 2,
    PvrLegacyPixelType.MglPvrtc4 or PvrLegacyPixelType.GlPvrtc4 or PvrLegacyPixelType.D3dDxt1 or PvrLegacyPixelType.Etc1 => 4,
    PvrLegacyPixelType.D3dDxt2 or PvrLegacyPixelType.D3dDxt3 or PvrLegacyPixelType.D3dDxt4 or PvrLegacyPixelType.D3dDxt5 => 8,
    _ => 0,
  };

  /// <summary>The nominal bits a texel, as the header's bit count states it.</summary>
  public static int BitsPerPixel(PvrLegacyPixelType type) => _BitsPerPixel(type);

  /// <summary>Whether the type is block-compressed, so its data keeps its own texel order whatever the twiddle flag says.</summary>
  public static bool IsCompressed(PvrLegacyPixelType type) => _IsPvrtc(type) || type is PvrLegacyPixelType.D3dDxt1
    or PvrLegacyPixelType.D3dDxt2 or PvrLegacyPixelType.D3dDxt3 or PvrLegacyPixelType.D3dDxt4 or PvrLegacyPixelType.D3dDxt5
    or PvrLegacyPixelType.Etc1;

  private static bool _IsPvrtc(PvrLegacyPixelType type)
    => type is PvrLegacyPixelType.MglPvrtc2 or PvrLegacyPixelType.GlPvrtc2 or PvrLegacyPixelType.MglPvrtc4 or PvrLegacyPixelType.GlPvrtc4;

  /// <summary>The name of the compression, or "none".</summary>
  public static string Compression(PvrLegacyPixelType type) => type switch {
    PvrLegacyPixelType.MglPvrtc2 or PvrLegacyPixelType.GlPvrtc2 => "PVRTC 2bpp",
    PvrLegacyPixelType.MglPvrtc4 or PvrLegacyPixelType.GlPvrtc4 => "PVRTC 4bpp",
    PvrLegacyPixelType.D3dDxt1 => "DXT1",
    PvrLegacyPixelType.D3dDxt2 => "DXT2",
    PvrLegacyPixelType.D3dDxt3 => "DXT3",
    PvrLegacyPixelType.D3dDxt4 => "DXT4",
    PvrLegacyPixelType.D3dDxt5 => "DXT5",
    PvrLegacyPixelType.Etc1 => "ETC1",
    _ => "none",
  };

  /// <summary>The bytes one mipmap level of the given size takes.</summary>
  public static long LevelSize(PvrLegacyPixelType type, int width, int height) {
    if (_IsPvrtc(type))
      return PvrtcDecoder.CompressedSize(width, height, _BitsPerPixel(type) == 2);

    if (IsCompressed(type))
      return (long)((width + 3) / 4) * ((height + 3) / 4) * (_BitsPerPixel(type) * 2);

    return (long)width * height * _BitsPerPixel(type) / 8;
  }

  /// <summary>The bytes one surface takes: every mipmap level, largest first.</summary>
  public static long SurfaceSize(PvrLegacyPixelType type, int width, int height, int levels) {
    var total = 0L;
    for (var level = 0; level < levels; ++level)
      total += LevelSize(type, Math.Max(1, width >> level), Math.Max(1, height >> level));

    return total;
  }

  /// <summary>Decodes one level to RGBA.</summary>
  public static byte[] Decode(PvrLegacyPixelType type, ReadOnlySpan<byte> data, int width, int height, bool twiddled) {
    var rgba = new byte[width * height * 4];
    switch (type) {
      case PvrLegacyPixelType.MglPvrtc2 or PvrLegacyPixelType.GlPvrtc2:
        PvrtcDecoder.Decode2Bpp(data, width, height, rgba);
        return rgba;
      case PvrLegacyPixelType.MglPvrtc4 or PvrLegacyPixelType.GlPvrtc4:
        PvrtcDecoder.Decode4Bpp(data, width, height, rgba);
        return rgba;
      case PvrLegacyPixelType.D3dDxt1:
        Bc1Decoder.DecodeImage(data, width, height, rgba);
        return rgba;
      case PvrLegacyPixelType.D3dDxt2 or PvrLegacyPixelType.D3dDxt3:
        Bc2Decoder.DecodeImage(data, width, height, rgba);
        if (type == PvrLegacyPixelType.D3dDxt2)
          _Unpremultiply(rgba);
        return rgba;
      case PvrLegacyPixelType.D3dDxt4 or PvrLegacyPixelType.D3dDxt5:
        Bc3Decoder.DecodeImage(data, width, height, rgba);
        if (type == PvrLegacyPixelType.D3dDxt4)
          _Unpremultiply(rgba);
        return rgba;
      case PvrLegacyPixelType.Etc1:
        Etc1Decoder.DecodeImage(data, width, height, rgba);
        return rgba;
    }

    if (twiddled && (!_IsPowerOfTwo(width) || !_IsPowerOfTwo(height)))
      throw new InvalidDataException($"A twiddled {width}x{height} texture cannot be untwiddled: its sides are not powers of two.");

    var bytes = _BitsPerPixel(type) / 8;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var index = twiddled ? Twiddle(width, height, x, y) : y * width + x;
        _DecodeTexel(type, data.Slice(index * bytes, bytes), rgba.AsSpan((y * width + x) * 4, 4));
      }

    return rgba;
  }

  private static void _DecodeTexel(PvrLegacyPixelType type, ReadOnlySpan<byte> texel, Span<byte> rgba) {
    int r, g, b, a = 0xFF;
    switch (type) {
      case PvrLegacyPixelType.GlRgba8888:
        texel.CopyTo(rgba);
        return;
      case PvrLegacyPixelType.GlBgra8888:
        (r, g, b, a) = (texel[2], texel[1], texel[0], texel[3]);
        break;
      case PvrLegacyPixelType.GlRgb888:
        (r, g, b) = (texel[0], texel[1], texel[2]);
        break;
      case PvrLegacyPixelType.MglI8 or PvrLegacyPixelType.GlI8:
        r = g = b = texel[0];
        break;
      case PvrLegacyPixelType.GlA8:
        (r, g, b, a) = (0, 0, 0, texel[0]);
        break;
      case PvrLegacyPixelType.MglAi88 or PvrLegacyPixelType.GlAi88:
        r = g = b = texel[0];
        a = texel[1];
        break;
      default: {
        var word = BinaryPrimitives.ReadUInt16LittleEndian(texel);
        (r, g, b, a) = type switch {
          PvrLegacyPixelType.GlRgba4444 => (_Scale(word >> 12, 4), _Scale(word >> 8, 4), _Scale(word >> 4, 4), _Scale(word, 4)),
          PvrLegacyPixelType.GlRgba5551 => (_Scale(word >> 11, 5), _Scale(word >> 6, 5), _Scale(word >> 1, 5), (word & 1) * 0xFF),
          PvrLegacyPixelType.GlRgb555 => (_Scale(word >> 11, 5), _Scale(word >> 6, 5), _Scale(word >> 1, 5), 0xFF),
          PvrLegacyPixelType.GlRgb565 or PvrLegacyPixelType.MglRgb565 => (_Scale(word >> 11, 5), _Scale(word >> 5, 6), _Scale(word, 5), 0xFF),
          PvrLegacyPixelType.MglArgb4444 => (_Scale(word >> 8, 4), _Scale(word >> 4, 4), _Scale(word, 4), _Scale(word >> 12, 4)),
          PvrLegacyPixelType.MglArgb1555 => (_Scale(word >> 10, 5), _Scale(word >> 5, 5), _Scale(word, 5), (word >> 15) * 0xFF),
          PvrLegacyPixelType.MglRgb555 => (_Scale(word >> 10, 5), _Scale(word >> 5, 5), _Scale(word, 5), 0xFF),
          _ => throw new InvalidDataException($"Pixel type 0x{(byte)type:X2} is not an uncompressed type."),
        };
        break;
      }
    }

    rgba[0] = (byte)r;
    rgba[1] = (byte)g;
    rgba[2] = (byte)b;
    rgba[3] = (byte)a;
  }

  /// <summary>Widens the low <paramref name="bits"/> bits of a field to eight by replicating them.</summary>
  private static int _Scale(int value, int bits) {
    var field = value & ((1 << bits) - 1);
    return bits switch {
      4 => field * 0x11,
      5 => field << 3 | field >> 2,
      _ => field << 2 | field >> 4,
    };
  }

  private static void _Unpremultiply(byte[] rgba) {
    for (var i = 0; i < rgba.Length; i += 4) {
      var a = rgba[i + 3];
      if (a is 0 or 0xFF)
        continue;

      for (var c = 0; c < 3; ++c)
        rgba[i + c] = (byte)Math.Min(0xFF, (rgba[i + c] * 0xFF + a / 2) / a);
    }
  }

  private static bool _IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

  /// <summary>The Morton index of a texel, as PowerVR hardware twiddles: the bits of the shorter side interleaved with y lowest, the rest of the longer side's coordinate above them.</summary>
  public static int Twiddle(int width, int height, int x, int y) {
    var minimum = width;
    var rest = y;
    if (height < width) {
      minimum = height;
      rest = x;
    }

    var result = 0;
    var shift = 0;
    for (var bit = 1; bit < minimum; bit <<= 1, ++shift) {
      if ((y & bit) != 0)
        result |= 1 << (2 * shift);

      if ((x & bit) != 0)
        result |= 2 << (2 * shift);
    }

    return result | (rest >> shift) << (2 * shift);
  }
}
