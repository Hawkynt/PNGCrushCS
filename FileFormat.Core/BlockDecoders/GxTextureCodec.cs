using System;
using System.Buffers.Binary;

namespace FileFormat.Core.BlockDecoders;

/// <summary>The GameCube / Wii GX texture formats, numbered as the hardware, TPL, BTI and GVR number them.</summary>
public enum GxTextureFormat : byte {
  I4 = 0x00,
  I8 = 0x01,
  IA4 = 0x02,
  IA8 = 0x03,
  Rgb565 = 0x04,
  Rgb5A3 = 0x05,
  Rgba8 = 0x06,
  C4 = 0x08,
  C8 = 0x09,
  C14X2 = 0x0A,
  Cmpr = 0x0E,
}

/// <summary>The GX palette (TLUT) formats.</summary>
public enum GxPaletteFormat : byte {
  IA8 = 0x00,
  Rgb565 = 0x01,
  Rgb5A3 = 0x02,
}

/// <summary>Decodes and encodes GameCube / Wii GX textures: tiled blocks of big-endian pixels.</summary>
/// <remarks>
/// Every format stores the picture as blocks of 32 bytes, left to right and top to bottom, padded
/// to whole blocks: 8x8 pixels at 4 bits, 8x4 at 8 bits, 4x4 at 16 bits. RGBA8 takes two 32-byte
/// halves for each 4x4 block, alpha and red first, then green and blue. CMPR is 8x8 tiles of four
/// DXT1 sub-blocks with big-endian colours and the index pairs in reverse order within each byte;
/// they are turned into ordinary BC1 blocks and decoded by <see cref="Bc1Decoder"/>.
/// <para/>
/// Channel widths are widened by bit replication, as the hardware does. Intensity formats are
/// decoded as opaque grey, as the converted PuyoTools codecs do; the hardware also feeds the
/// intensity to alpha. Decoded pixels are RGBA, four bytes each, row-major.
/// </remarks>
public static class GxTextureCodec {

  /// <summary>Block width, block height and bits a pixel of a format.</summary>
  public static (int Width, int Height, int Bits) BlockShape(GxTextureFormat format) => format switch {
    GxTextureFormat.I4 or GxTextureFormat.C4 or GxTextureFormat.Cmpr => (8, 8, 4),
    GxTextureFormat.I8 or GxTextureFormat.IA4 or GxTextureFormat.C8 => (8, 4, 8),
    GxTextureFormat.IA8 or GxTextureFormat.Rgb565 or GxTextureFormat.Rgb5A3 or GxTextureFormat.C14X2 => (4, 4, 16),
    GxTextureFormat.Rgba8 => (4, 4, 32),
    _ => throw new NotSupportedException($"GX texture format 0x{(byte)format:X2} is not a known format."),
  };

  /// <summary>Whether <paramref name="format"/> is one of the known formats.</summary>
  public static bool IsKnown(GxTextureFormat format) => format is GxTextureFormat.I4 or GxTextureFormat.I8 or GxTextureFormat.IA4
    or GxTextureFormat.IA8 or GxTextureFormat.Rgb565 or GxTextureFormat.Rgb5A3 or GxTextureFormat.Rgba8
    or GxTextureFormat.C4 or GxTextureFormat.C8 or GxTextureFormat.C14X2 or GxTextureFormat.Cmpr;

  /// <summary>Whether <paramref name="format"/> is one of the known palette formats.</summary>
  public static bool IsKnown(GxPaletteFormat format) => format is GxPaletteFormat.IA8 or GxPaletteFormat.Rgb565 or GxPaletteFormat.Rgb5A3;

  /// <summary>Colours an indexed format addresses, or nought for a direct one.</summary>
  public static int PaletteEntries(GxTextureFormat format) => format switch {
    GxTextureFormat.C4 => 16,
    GxTextureFormat.C8 => 256,
    GxTextureFormat.C14X2 => 16384,
    _ => 0,
  };

  /// <summary>Bytes a picture of the given size takes, padded to whole blocks.</summary>
  public static long GetDataSize(GxTextureFormat format, int width, int height) {
    var (bw, bh, bits) = BlockShape(format);
    var blocksX = ((long)width + bw - 1) / bw;
    var blocksY = ((long)height + bh - 1) / bh;
    return blocksX * blocksY * bw * bh * bits / 8;
  }

  /// <summary>A side of mipmap level <paramref name="level"/>: halved and rounded down per level, never below one.</summary>
  public static int LevelSide(int side, int level) => Math.Max(1, side >> Math.Min(level, 31));

  /// <summary>Bytes of level <paramref name="level"/> of a mipmap chain, padded to whole blocks.</summary>
  public static long GetLevelSize(GxTextureFormat format, int width, int height, int level)
    => GetDataSize(format, LevelSide(width, level), LevelSide(height, level));

  /// <summary>Bytes the first <paramref name="levels"/> levels of a mipmap chain take together, each padded to whole blocks.</summary>
  public static long GetMipChainSize(GxTextureFormat format, int width, int height, int levels) {
    long total = 0;
    for (var level = 0; level < levels; ++level)
      total += GetLevelSize(format, width, height, level);

    return total;
  }

  /// <summary>The number of levels a full mipmap chain of a picture has, down to 1x1.</summary>
  public static int FullChainLevels(int width, int height) => 32 - int.LeadingZeroCount(Math.Max(1, Math.Max(width, height)));

  /// <summary>
  /// The RGBA palette an indexed picture is drawn with: the stored entries decoded, the rest
  /// transparent black; with no stored palette at all, a grey ramp over the addressable entries.
  /// </summary>
  /// <param name="format">The texture format; a direct format yields an empty palette.</param>
  /// <param name="paletteFormat">The palette format of the stored entries.</param>
  /// <param name="stored">The stored entries, two bytes each, big-endian.</param>
  /// <param name="missing">Whether the palette is absent, as when it lives in a file that was not found.</param>
  public static byte[] BuildPalette(GxTextureFormat format, GxPaletteFormat paletteFormat, ReadOnlySpan<byte> stored, bool missing) {
    var entries = PaletteEntries(format);
    if (entries == 0)
      return [];

    var palette = new byte[entries * 4];
    if (missing) {
      for (var i = 0; i < entries; ++i) {
        var grey = (byte)(i * 0xFF / (entries - 1));
        palette[i * 4] = palette[i * 4 + 1] = palette[i * 4 + 2] = grey;
        palette[i * 4 + 3] = 0xFF;
      }

      return palette;
    }

    DecodePalette(paletteFormat, stored, Math.Min(entries, stored.Length / 2), palette);
    return palette;
  }

  /// <summary>Decodes <paramref name="count"/> palette entries (two bytes each, big-endian) to RGBA.</summary>
  public static void DecodePalette(GxPaletteFormat format, ReadOnlySpan<byte> data, int count, Span<byte> rgba) {
    for (var i = 0; i < count; ++i) {
      var value = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]);
      var target = rgba.Slice(i * 4, 4);
      switch (format) {
        case GxPaletteFormat.IA8:
          _Intensity(target, (byte)value, (byte)(value >> 8));
          break;
        case GxPaletteFormat.Rgb565:
          _Rgb565(target, value);
          break;
        case GxPaletteFormat.Rgb5A3:
          _Rgb5A3(target, value);
          break;
        default:
          throw new NotSupportedException($"GX palette format 0x{(byte)format:X2} is not a known format.");
      }
    }
  }

  /// <summary>Decodes a picture to RGBA.</summary>
  /// <param name="format">The texture format.</param>
  /// <param name="data">At least <see cref="GetDataSize"/> bytes.</param>
  /// <param name="width">Width in pixels.</param>
  /// <param name="height">Height in pixels.</param>
  /// <param name="rgba">Four bytes a pixel.</param>
  /// <param name="palette">For indexed formats, the palette as RGBA; indices beyond it decode as transparent black.</param>
  public static void Decode(GxTextureFormat format, ReadOnlySpan<byte> data, int width, int height, Span<byte> rgba, ReadOnlySpan<byte> palette = default) {
    if (format == GxTextureFormat.Cmpr) {
      _DecodeCmpr(data, width, height, rgba);
      return;
    }

    var (bw, bh, bits) = BlockShape(format);
    var blockBytes = bw * bh * bits / 8;
    var blocksX = (width + bw - 1) / bw;
    var blocksY = (height + bh - 1) / bh;
    var at = 0;
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        var block = data.Slice(at, blockBytes);
        at += blockBytes;
        for (var py = 0; py < bh; ++py) {
          var y = by * bh + py;
          if (y >= height)
            break;

          for (var px = 0; px < bw; ++px) {
            var x = bx * bw + px;
            if (x >= width)
              continue;

            var i = py * bw + px;
            var target = rgba.Slice((y * width + x) * 4, 4);
            switch (format) {
              case GxTextureFormat.I4:
                _Intensity(target, (byte)(_Nibble(block, i) * 0x11), 0xFF);
                break;
              case GxTextureFormat.I8:
                _Intensity(target, block[i], 0xFF);
                break;
              case GxTextureFormat.IA4:
                _Intensity(target, (byte)((block[i] & 0x0F) * 0x11), (byte)((block[i] >> 4) * 0x11));
                break;
              case GxTextureFormat.IA8:
                _Intensity(target, block[i * 2 + 1], block[i * 2]);
                break;
              case GxTextureFormat.Rgb565:
                _Rgb565(target, BinaryPrimitives.ReadUInt16BigEndian(block[(i * 2)..]));
                break;
              case GxTextureFormat.Rgb5A3:
                _Rgb5A3(target, BinaryPrimitives.ReadUInt16BigEndian(block[(i * 2)..]));
                break;
              case GxTextureFormat.Rgba8:
                target[0] = block[i * 2 + 1];
                target[1] = block[32 + i * 2];
                target[2] = block[32 + i * 2 + 1];
                target[3] = block[i * 2];
                break;
              case GxTextureFormat.C4:
                _Index(target, palette, _Nibble(block, i));
                break;
              case GxTextureFormat.C8:
                _Index(target, palette, block[i]);
                break;
              case GxTextureFormat.C14X2:
                _Index(target, palette, BinaryPrimitives.ReadUInt16BigEndian(block[(i * 2)..]) & 0x3FFF);
                break;
            }
          }
        }
      }
  }

  /// <summary>Encodes an RGBA picture in a direct format; indexed formats and CMPR are not encoded here.</summary>
  /// <param name="format">I4, I8, IA4, IA8, RGB565, RGB5A3 or RGBA8.</param>
  /// <param name="rgba">Four bytes a pixel.</param>
  /// <param name="width">Width in pixels.</param>
  /// <param name="height">Height in pixels.</param>
  /// <param name="data">At least <see cref="GetDataSize"/> bytes, zeroed; padding pixels stay nought.</param>
  public static void Encode(GxTextureFormat format, ReadOnlySpan<byte> rgba, int width, int height, Span<byte> data) {
    if (format is GxTextureFormat.C4 or GxTextureFormat.C8 or GxTextureFormat.C14X2 or GxTextureFormat.Cmpr)
      throw new NotSupportedException($"GX texture format {format} is not encoded here.");

    var (bw, bh, bits) = BlockShape(format);
    var blockBytes = bw * bh * bits / 8;
    var blocksX = (width + bw - 1) / bw;
    var blocksY = (height + bh - 1) / bh;
    var at = 0;
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        var block = data.Slice(at, blockBytes);
        at += blockBytes;
        for (var py = 0; py < bh; ++py) {
          var y = by * bh + py;
          if (y >= height)
            break;

          for (var px = 0; px < bw; ++px) {
            var x = bx * bw + px;
            if (x >= width)
              continue;

            var i = py * bw + px;
            var source = rgba.Slice((y * width + x) * 4, 4);
            int r = source[0], g = source[1], b = source[2], a = source[3];
            var grey = (r * 77 + g * 150 + b * 29 + 128) >> 8;
            switch (format) {
              case GxTextureFormat.I4:
                block[i >> 1] |= (byte)((i & 1) == 0 ? (grey >> 4) << 4 : grey >> 4);
                break;
              case GxTextureFormat.I8:
                block[i] = (byte)grey;
                break;
              case GxTextureFormat.IA4:
                block[i] = (byte)((a >> 4) << 4 | grey >> 4);
                break;
              case GxTextureFormat.IA8:
                block[i * 2] = (byte)a;
                block[i * 2 + 1] = (byte)grey;
                break;
              case GxTextureFormat.Rgb565:
                BinaryPrimitives.WriteUInt16BigEndian(block[(i * 2)..], (ushort)((r >> 3) << 11 | (g >> 2) << 5 | b >> 3));
                break;
              case GxTextureFormat.Rgb5A3:
                BinaryPrimitives.WriteUInt16BigEndian(block[(i * 2)..], a >> 5 == 7
                  ? (ushort)(0x8000 | (r >> 3) << 10 | (g >> 3) << 5 | b >> 3)
                  : (ushort)((a >> 5) << 12 | (r >> 4) << 8 | (g >> 4) << 4 | b >> 4));
                break;
              case GxTextureFormat.Rgba8:
                block[i * 2] = (byte)a;
                block[i * 2 + 1] = (byte)r;
                block[32 + i * 2] = (byte)g;
                block[32 + i * 2 + 1] = (byte)b;
                break;
            }
          }
        }
      }
  }

  private static void _DecodeCmpr(ReadOnlySpan<byte> data, int width, int height, Span<byte> rgba) {
    var tilesX = (width + 7) / 8;
    var tilesY = (height + 7) / 8;
    Span<byte> bc1 = stackalloc byte[8];
    Span<byte> pixels = stackalloc byte[64];
    var at = 0;
    for (var ty = 0; ty < tilesY; ++ty)
      for (var tx = 0; tx < tilesX; ++tx)
        for (var sub = 0; sub < 4; ++sub) {
          var source = data.Slice(at, 8);
          at += 8;

          // Big-endian colours become little-endian; the four 2-bit indices of each row are
          // stored leftmost-first in the high bits, the reverse of BC1.
          bc1[0] = source[1];
          bc1[1] = source[0];
          bc1[2] = source[3];
          bc1[3] = source[2];
          for (var row = 0; row < 4; ++row) {
            var v = source[4 + row];
            bc1[4 + row] = (byte)((v >> 6) & 3 | ((v >> 4) & 3) << 2 | ((v >> 2) & 3) << 4 | (v & 3) << 6);
          }

          Bc1Decoder.DecodeBlock(bc1, pixels);
          var x0 = tx * 8 + (sub & 1) * 4;
          var y0 = ty * 8 + (sub >> 1) * 4;
          for (var py = 0; py < 4; ++py) {
            var y = y0 + py;
            if (y >= height)
              break;

            for (var px = 0; px < 4; ++px) {
              var x = x0 + px;
              if (x < width)
                pixels.Slice((py * 4 + px) * 4, 4).CopyTo(rgba[((y * width + x) * 4)..]);
            }
          }
        }
  }

  private static int _Nibble(ReadOnlySpan<byte> block, int i) => (i & 1) == 0 ? block[i >> 1] >> 4 : block[i >> 1] & 0x0F;

  private static void _Intensity(Span<byte> target, byte intensity, byte alpha) {
    target[0] = intensity;
    target[1] = intensity;
    target[2] = intensity;
    target[3] = alpha;
  }

  private static void _Rgb565(Span<byte> target, int value) {
    target[0] = _Widen5(value >> 11);
    target[1] = (byte)(((value >> 5) & 0x3F) << 2 | ((value >> 5) & 0x3F) >> 4);
    target[2] = _Widen5(value);
    target[3] = 0xFF;
  }

  private static void _Rgb5A3(Span<byte> target, int value) {
    if ((value & 0x8000) != 0) {
      target[0] = _Widen5(value >> 10);
      target[1] = _Widen5(value >> 5);
      target[2] = _Widen5(value);
      target[3] = 0xFF;
      return;
    }

    var alpha = (value >> 12) & 7;
    target[0] = (byte)(((value >> 8) & 0xF) * 0x11);
    target[1] = (byte)(((value >> 4) & 0xF) * 0x11);
    target[2] = (byte)((value & 0xF) * 0x11);
    target[3] = (byte)(alpha << 5 | alpha << 2 | alpha >> 1);
  }

  private static byte _Widen5(int value) {
    value &= 0x1F;
    return (byte)(value << 3 | value >> 2);
  }

  private static void _Index(Span<byte> target, ReadOnlySpan<byte> palette, int index) {
    if ((index + 1) * 4 <= palette.Length)
      palette.Slice(index * 4, 4).CopyTo(target);
    else
      target.Clear();
  }
}
