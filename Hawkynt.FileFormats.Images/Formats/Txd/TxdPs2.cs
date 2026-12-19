using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Txd;

/// <summary>Decodes RenderWare PS2 native textures: the GS transfer layout of their pixels and CLUT.</summary>
/// <remarks>
/// Converted from librw's <c>src/ps2/ps2raster.cpp</c> (MIT): <c>transferMinSize</c>, the swizzle
/// flags of <c>rasterCreateTexture</c> and <c>readNativeTexture</c>, <c>swizzle</c> and
/// <c>unswizzleRaster</c>, <c>convertCSM1_32</c>, <c>rasterToImage</c>; and <c>expandPal4</c>,
/// <c>copyPal8</c> and the 1555 conversions of <c>src/raster.cpp</c>.
/// <list type="bullet">
/// <item>Raster struct version 2 or more: every level is preceded by a 0x50-byte GIF packet, and so
/// is the palette, which follows the pixel block of <c>pixelSize</c> bytes. 8-bit textures are
/// swizzled; 4-bit ones too when the raster struct's library version is above 3.1.0.0.</item>
/// <item>Version 1: raw pixels then the palette, 8-bit textures swizzled. Version 0: nothing swizzled.</item>
/// </list>
/// Alpha is stored with 0x80 as opaque and scaled by 255/128 (clamped here; librw wraps above 0x80).
/// </remarks>
internal static class TxdPs2 {

  private const int _GIF_PACKET = 0x50;

  private const int _PSMCT32 = 0x00;
  private const int _PSMCT24 = 0x01;
  private const int _PSMCT16S = 0x0A;
  private const int _PSMT8 = 0x13;
  private const int _PSMT4 = 0x14;

  /// <summary>The version a RenderWare library stamp encodes, as librw's <c>libraryIDUnpackVersion</c>.</summary>
  internal static uint UnpackVersion(uint stamp)
    => (stamp & 0xFFFF0000) != 0 ? ((stamp >> 14 & 0x3FF00) + 0x30000) | (stamp >> 16 & 0x3F) : stamp << 8;

  /// <summary>The smallest transfer rectangle of a pixel storage mode: rows are at least this wide and tall.</summary>
  internal static (int Width, int Height) TransferMinSize(int psm, bool swizzled8, bool swizzled4) {
    if (swizzled8 && psm == _PSMT8)
      return (16, 4);
    if (swizzled4 && psm == _PSMT4)
      return (32, 4);

    return (psm switch { _PSMCT32 => 2, _PSMCT16S => 4, _ => 8 }, 1);
  }

  /// <summary>Where a texel of a swizzled 8-bit (or, per nibble, 4-bit) level sits within its group of four rows.</summary>
  internal static int Swizzle(int x, int y, int logWidth) {
    static int Bit(int v, int n) => (v >> n) & 1;
    x ^= (Bit(y, 1) ^ Bit(y, 2)) << 2;
    var nx = (x & 7) | ((x >> 1) & ~7);
    var ny = (y & 1) | ((y >> 1) & ~1);
    var n = Bit(y, 1) | Bit(x, 3) << 1;
    return n | nx << 2 | ny << (logWidth - 1 + 2);
  }

  internal static RawImage Decode(TxdTexture texture) {
    var header = texture.Ps2RasterHeader;
    if (header is not { Length: TxdFile.Ps2RasterHeaderSize } || texture.Levels.Count == 0)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' has no raster struct.");

    int width = texture.Width, height = texture.Height;
    var version = BinaryPrimitives.ReadInt16LittleEndian(header.AsSpan(14));
    var pixelSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(48));
    var paletteSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(52));
    var data = texture.Levels[0];
    if ((long)pixelSize + paletteSize > data.Length)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' claims {pixelSize} + {paletteSize} bytes but stores {data.Length}.");

    var pixelFormat = texture.RasterFormat & 0xF00;
    var pal8 = texture.IsPal8;
    var pal4 = !pal8 && texture.IsPal4;
    var newStyle = version >= 2;
    bool swizzled8, swizzled4;
    if (newStyle) {
      swizzled8 = pal8;
      swizzled4 = pal4 && UnpackVersion(texture.Ps2RasterStamp) > 0x31000;
    } else {
      swizzled8 = pal8 && version == 1;
      swizzled4 = false;
    }

    var psm = pal8 ? _PSMT8 : pal4 ? _PSMT4 : pixelFormat switch {
      TxdFile.RasterC8888 => _PSMCT32,
      TxdFile.RasterC888 => _PSMCT24,
      TxdFile.RasterC1555 or TxdFile.RasterC555 => _PSMCT16S,
      _ => throw new NotSupportedException($"PS2 raster format 0x{texture.RasterFormat:X4} of texture '{texture.Name}' is not decoded; C8888, C888, C1555 and C555 are."),
    };

    if (newStyle && pixelSize < _GIF_PACKET)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' has a pixel block shorter than its GIF packet.");

    var pixels = data.AsSpan(newStyle ? _GIF_PACKET : 0, (int)pixelSize - (newStyle ? Math.Min((int)pixelSize, _GIF_PACKET) : 0));
    if (pal8 || pal4)
      return _DecodePalettised(texture, data.AsSpan((int)pixelSize, (int)paletteSize), pixels, psm, newStyle, swizzled8, swizzled4);

    var bpp = psm == _PSMCT16S ? 2 : 4;
    if ((long)width * height * bpp > pixels.Length)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' needs {(long)width * height * bpp} bytes of pixels but stores {pixels.Length}.");

    // librw reads direct-colour levels row after row at the raster's own width.
    var rgba = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i)
      _Colour(pixelFormat, pixels.Slice(i * bpp, bpp), rgba.AsSpan(i * 4, 4));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  private static RawImage _DecodePalettised(TxdTexture texture, ReadOnlySpan<byte> paletteBlock, ReadOnlySpan<byte> pixels, int psm, bool newStyle, bool swizzled8, bool swizzled4) {
    int width = texture.Width, height = texture.Height;
    var pal8 = psm == _PSMT8;
    var entries = pal8 ? 256 : 16;
    var pixelFormat = texture.RasterFormat & 0xF00;
    var entrySize = pixelFormat switch {
      TxdFile.RasterC8888 => 4,
      TxdFile.RasterC1555 => 2,
      _ => throw new NotSupportedException($"PS2 palette format 0x{pixelFormat:X3} of texture '{texture.Name}' is not decoded; C8888 and C1555 are."),
    };

    var palette = paletteBlock[(newStyle ? Math.Min(paletteBlock.Length, _GIF_PACKET) : 0)..];
    if (palette.Length < entries * entrySize)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' stores fewer than {entries} palette entries.");

    var colours = new byte[entries * 4];
    for (var i = 0; i < entries; ++i) {
      // The GS reads 256-entry CLUTs in CSM1 order: index bits 3 and 4 swapped.
      var stored = pal8 && (i & 0x18) is 0x08 or 0x10 ? i ^ 0x18 : i;
      _Colour(pixelFormat, palette.Slice(stored * entrySize, entrySize), colours.AsSpan(i * 4, 4));
    }

    var (minWidth, minHeight) = TransferMinSize(psm, swizzled8, swizzled4);
    var rowWidth = Math.Max(width, minWidth);
    var rows = Math.Max(height, minHeight);
    var logWidth = 0;
    for (var i = 1; i < rowWidth; i *= 2)
      ++logWidth;

    // Check the stored size before allocating an unswizzled copy (one index a byte, row stride rowWidth).
    var swizzled = pal8 ? swizzled8 : swizzled4;
    var groups = (rows + 3) / 4;
    var needed = swizzled
      ? (long)groups * (pal8 ? 4L << logWidth : 2L << logWidth)
      : (long)(pal8 ? rowWidth : rowWidth / 2) * (rows - 1) + (pal8 ? width : width / 2);
    if (needed > pixels.Length)
      throw new InvalidDataException($"PS2 texture '{texture.Name}' needs {needed} bytes of pixels but stores {pixels.Length}.");

    var indices = new byte[groups * 4 * rowWidth];
    if (swizzled) {
      // Four rows at a time, the rows 1 << logWidth texels apart.
      var groupBytes = pal8 ? 4 << logWidth : 2 << logWidth;
      var mask = (1 << (logWidth + 2)) - 1;
      for (var y = 0; y < rows; y += 4) {
        var group = pixels.Slice(y / 4 * groupBytes, groupBytes);
        for (var i = 0; i < 4 && y + i < rows; ++i)
          for (var x = 0; x < rowWidth; ++x) {
            var s = Swizzle(x, y + i, logWidth) & mask;
            indices[(y + i) * rowWidth + x] = pal8 ? group[s] : (byte)((s & 1) != 0 ? group[s >> 1] >> 4 : group[s >> 1] & 0xF);
          }
      }
    } else {
      var stride = pal8 ? rowWidth : rowWidth / 2;
      for (var y = 0; y < height; ++y)
        if (pal8)
          pixels.Slice(y * stride, width).CopyTo(indices.AsSpan(y * rowWidth));
        else
          for (var x = 0; x < width / 2; ++x) {
            var b = pixels[y * stride + x];
            indices[y * rowWidth + 2 * x] = (byte)(b & 0xF);
            indices[y * rowWidth + 2 * x + 1] = (byte)(b >> 4);
          }
    }

    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        colours.AsSpan(indices[y * rowWidth + x] % entries * 4, 4).CopyTo(rgba.AsSpan((y * width + x) * 4));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>A GS colour: 32-bit R, G, B, A bytes with 0x80 opaque; 16-bit R in the low bits, then G, B and the alpha bit.</summary>
  private static void _Colour(uint format, ReadOnlySpan<byte> source, Span<byte> rgba) {
    switch (format) {
      case TxdFile.RasterC8888:
        rgba[0] = source[0];
        rgba[1] = source[1];
        rgba[2] = source[2];
        rgba[3] = (byte)Math.Min(255, source[3] * 255 / 128);
        return;
      case TxdFile.RasterC888:
        rgba[0] = source[0];
        rgba[1] = source[1];
        rgba[2] = source[2];
        rgba[3] = 255;
        return;
      default: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(source);
        rgba[0] = (byte)((v & 0x1F) * 255 / 31);
        rgba[1] = (byte)((v >> 5 & 0x1F) * 255 / 31);
        rgba[2] = (byte)((v >> 10 & 0x1F) * 255 / 31);
        rgba[3] = format == TxdFile.RasterC555 || (v & 0x8000) != 0 ? (byte)255 : (byte)0;
        return;
      }
    }
  }
}
