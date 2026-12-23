using System;
using System.Buffers.Binary;
using System.Numerics;

namespace FileFormat.DreamcastPvr;

/// <summary>The PowerVR2 layouts and texel formats: twiddling, VQ, palettes, YUV422 and bump.</summary>
/// <remarks>
/// Layout sizes and the mipmap padding follow PuyoTools' PVR codecs; YUV422 and bump decoding,
/// and the small-VQ codebook sizes, follow KallistiOS pvrtex. See SPEC.md and the notice beside it.
/// </remarks>
internal static class DreamcastPvrCodec {

  /// <summary>Bytes in a VQ codebook entry: four 16-bit texels.</summary>
  internal const int CodebookEntryBytes = 8;

  internal static bool IsKnown(DreamcastPvrDataFormat format) => format is >= DreamcastPvrDataFormat.SquareTwiddled and <= DreamcastPvrDataFormat.RectangleTwiddled
    or DreamcastPvrDataFormat.SmallVq or DreamcastPvrDataFormat.SmallVqMipmaps or DreamcastPvrDataFormat.SquareTwiddledMipmapsAlt;

  internal static bool IsKnownTexel(DreamcastPvrPixelFormat format) => format is >= DreamcastPvrPixelFormat.Argb1555 and <= DreamcastPvrPixelFormat.Bump;

  internal static bool IsVq(DreamcastPvrDataFormat format) => format is DreamcastPvrDataFormat.Vq or DreamcastPvrDataFormat.VqMipmaps
    or DreamcastPvrDataFormat.SmallVq or DreamcastPvrDataFormat.SmallVqMipmaps;

  /// <summary>Bits an index takes in a palettized format, or nought.</summary>
  internal static int IndexBits(DreamcastPvrDataFormat format) => format switch {
    DreamcastPvrDataFormat.Index4 or DreamcastPvrDataFormat.Index4Mipmaps => 4,
    DreamcastPvrDataFormat.Index8 or DreamcastPvrDataFormat.Index8Mipmaps => 8,
    _ => 0,
  };

  internal static bool IsRaster(DreamcastPvrDataFormat format) => format is DreamcastPvrDataFormat.Rectangle or DreamcastPvrDataFormat.RectangleMipmaps
    or DreamcastPvrDataFormat.Stride or DreamcastPvrDataFormat.StrideMipmaps;

  /// <summary>Whether the data carries smaller levels before the full-size one.</summary>
  /// <remarks>The rectangle and stride "mipmap" codes carry none: the hardware has no mipmaps for them.</remarks>
  internal static bool HasMipmaps(DreamcastPvrDataFormat format) => format is DreamcastPvrDataFormat.SquareTwiddledMipmaps
    or DreamcastPvrDataFormat.VqMipmaps or DreamcastPvrDataFormat.Index4Mipmaps or DreamcastPvrDataFormat.Index8Mipmaps
    or DreamcastPvrDataFormat.SmallVqMipmaps or DreamcastPvrDataFormat.SquareTwiddledMipmapsAlt;

  /// <summary>Codebook entries of a VQ texture: 256, or for small VQ fewer, chosen by the width.</summary>
  internal static int CodebookEntries(DreamcastPvrDataFormat format, int width) {
    var mip = format == DreamcastPvrDataFormat.SmallVqMipmaps;
    return format switch {
      DreamcastPvrDataFormat.Vq or DreamcastPvrDataFormat.VqMipmaps => 256,
      _ when width <= 16 => 16,
      _ when width <= 32 => mip ? 64 : 32,
      _ when width <= 64 => mip ? 256 : 128,
      _ => 256,
    };
  }

  /// <summary>Bytes a level of the given size takes.</summary>
  internal static long LevelBytes(DreamcastPvrDataFormat format, int width, int height) {
    var pixels = (long)width * height;
    if (IsVq(format))
      return Math.Max(pixels / 4, 1);

    return IndexBits(format) switch {
      4 => Math.Max(pixels / 2, 1),
      8 => pixels,
      _ => pixels * 2,
    };
  }

  /// <summary>The codebook, the smaller levels with their padding, and the full-size level, in bytes.</summary>
  internal static (long Codebook, long Mipmaps, long Main) Layout(DreamcastPvrDataFormat format, int width, int height) {
    var codebook = IsVq(format) ? CodebookEntries(format, width) * (long)CodebookEntryBytes : 0;
    long mipmaps = 0;
    if (HasMipmaps(format)) {
      // The 1x1 level is stored padded: to the size of a 2x1 level for 16-bit texels, of a 2x2 one
      // for palettized texels and the alternative twiddled code; VQ levels need no padding.
      mipmaps = format switch {
        DreamcastPvrDataFormat.SquareTwiddledMipmaps => 2,
        DreamcastPvrDataFormat.SquareTwiddledMipmapsAlt => 6,
        DreamcastPvrDataFormat.Index4Mipmaps => 1,
        DreamcastPvrDataFormat.Index8Mipmaps => 3,
        _ => 0,
      };
      for (var size = 1; size < width; size <<= 1)
        mipmaps += LevelBytes(format, size, size);
    }

    return (codebook, mipmaps, LevelBytes(format, width, height));
  }

  /// <summary>Where texel (x, y) of a twiddled picture is stored, counted in texels.</summary>
  /// <remarks>
  /// Bit n of y goes to bit 2n and bit n of x to bit 2n + 1, over the bits both sides share; a
  /// rectangle is a run of such squares along its longer side.
  /// </remarks>
  internal static int Twiddle(int x, int y, int width, int height) {
    var side = Math.Min(width, height);
    var index = 0;
    for (int bit = 0, mask = 1; mask < side; ++bit, mask <<= 1)
      index |= ((y & mask) << bit) | ((x & mask) << (bit + 1));

    var block = width > height ? x / side : y / side;
    return index + block * side * side;
  }

  /// <summary>Unpacks the full-size level to one 16-bit texel or palette index per pixel, row-major.</summary>
  internal static ushort[] Untile(DreamcastPvrDataFormat format, ReadOnlySpan<byte> codebook, ReadOnlySpan<byte> main, int width, int height) {
    var texels = new ushort[width * height];
    if (IsRaster(format)) {
      for (var i = 0; i < texels.Length; ++i)
        texels[i] = BinaryPrimitives.ReadUInt16LittleEndian(main[(i * 2)..]);

      return texels;
    }

    if (IsVq(format)) {
      // Each index covers a 2x2 square, the indices twiddled over the half-size grid and the four
      // texels of a codebook entry in twiddled order.
      int halfWidth = Math.Max(width / 2, 1), halfHeight = Math.Max(height / 2, 1);
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var entry = main[Twiddle(x >> 1, y >> 1, halfWidth, halfHeight)];
          var texel = ((x & 1) << 1) | (y & 1);
          var at = entry * CodebookEntryBytes + texel * 2;
          texels[y * width + x] = at + 2 <= codebook.Length ? BinaryPrimitives.ReadUInt16LittleEndian(codebook[at..]) : (ushort)0;
        }

      return texels;
    }

    var bits = IndexBits(format);
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var index = Twiddle(x, y, width, height);
        texels[y * width + x] = bits switch {
          4 => (ushort)((main[index >> 1] >> ((index & 1) * 4)) & 0x0F),
          8 => main[index],
          _ => BinaryPrimitives.ReadUInt16LittleEndian(main[(index * 2)..]),
        };
      }

    return texels;
  }

  /// <summary>Converts row-major 16-bit texels to RGBA.</summary>
  internal static void DecodeTexels(DreamcastPvrPixelFormat format, ReadOnlySpan<ushort> texels, int width, int height, Span<byte> rgba) {
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var target = rgba.Slice((y * width + x) * 4, 4);
        var value = texels[y * width + x];
        switch (format) {
          case DreamcastPvrPixelFormat.Yuv422: {
            // Two horizontal neighbours share U (low byte of the left texel) and V (low byte of the right).
            var left = x & ~1;
            var right = Math.Min(left + 1, width - 1);
            var u = (texels[y * width + left] & 0xFF) - 128;
            var v = right == left ? 0 : (texels[y * width + right] & 0xFF) - 128;
            _Yuv(target, value >> 8, u, v);
            break;
          }
          default:
            Decode16(format, value, target);
            break;
        }
      }
  }

  /// <summary>Decodes one 16-bit texel or palette entry; YUV422 needs its neighbour and is not decoded here.</summary>
  internal static void Decode16(DreamcastPvrPixelFormat format, int value, Span<byte> target) {
    switch (format) {
      case DreamcastPvrPixelFormat.Argb1555:
        target[0] = _Widen5(value >> 10);
        target[1] = _Widen5(value >> 5);
        target[2] = _Widen5(value);
        target[3] = (value & 0x8000) != 0 ? (byte)0xFF : (byte)0;
        break;
      case DreamcastPvrPixelFormat.Rgb565:
        target[0] = _Widen5(value >> 11);
        target[1] = (byte)(((value >> 5) & 0x3F) << 2 | ((value >> 5) & 0x3F) >> 4);
        target[2] = _Widen5(value);
        target[3] = 0xFF;
        break;
      case DreamcastPvrPixelFormat.Argb4444:
        target[0] = (byte)(((value >> 8) & 0xF) * 0x11);
        target[1] = (byte)(((value >> 4) & 0xF) * 0x11);
        target[2] = (byte)((value & 0xF) * 0x11);
        target[3] = (byte)(((value >> 12) & 0xF) * 0x11);
        break;
      case DreamcastPvrPixelFormat.Bump:
        _Bump(target, value);
        break;
      default:
        throw new NotSupportedException($"Dreamcast PVR pixel format {format} is not a 16-bit texel format.");
    }
  }

  /// <summary>Decodes a palette of the given entry format to RGBA.</summary>
  internal static byte[] DecodePalette(DreamcastPvrPixelFormat format, ReadOnlySpan<byte> data, int count) {
    var rgba = new byte[count * 4];
    for (var i = 0; i < count; ++i) {
      var target = rgba.AsSpan(i * 4, 4);
      if (format == DreamcastPvrPixelFormat.Argb8888) {
        target[0] = data[i * 4 + 2];
        target[1] = data[i * 4 + 1];
        target[2] = data[i * 4];
        target[3] = data[i * 4 + 3];
      } else
        Decode16(format, BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]), target);
    }

    return rgba;
  }

  /// <summary>Bytes a palette entry of the given format takes.</summary>
  internal static int PaletteEntryBytes(DreamcastPvrPixelFormat format) => format == DreamcastPvrPixelFormat.Argb8888 ? 4 : 2;

  /// <summary>KallistiOS pvrtex <c>ConvFromYUV</c>: fixed coefficients, truncated toward nought, then clamped.</summary>
  private static void _Yuv(Span<byte> target, int luma, int u, int v) {
    target[0] = _Clamp((int)(luma + 1.375 * v));
    target[1] = _Clamp((int)(luma - 0.34375 * u - 0.6875 * v));
    target[2] = _Clamp((int)(luma + 1.71875 * u));
    target[3] = 0xFF;
  }

  /// <summary>KallistiOS pvrtex <c>pxlSphericaltoABGR8888</c>: the normal mapped from [−1, 1] to [1, 255].</summary>
  private static void _Bump(Span<byte> target, int value) {
    var azimuth = (value & 0xFF) / 256.0f * (2 * MathF.PI);
    var altitude = (((value >> 8) & 0xFF) ^ 0xFF) / 255.0f * (MathF.PI / 2);
    target[0] = _Signed(MathF.Sin(altitude) * MathF.Cos(azimuth));
    target[1] = _Signed(MathF.Sin(altitude) * MathF.Sin(azimuth));
    target[2] = _Signed(MathF.Cos(altitude));
    target[3] = 0xFF;
  }

  private static byte _Signed(float value) => (byte)(Math.Clamp(value, -1f, 1f) * 127.0f + 128.0f);

  private static byte _Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

  private static byte _Widen5(int value) {
    value &= 0x1F;
    return (byte)(value << 3 | value >> 2);
  }

  /// <summary>Whether <paramref name="value"/> is a power of two.</summary>
  internal static bool IsPowerOfTwo(int value) => value > 0 && BitOperations.IsPow2(value);
}
