using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.XboxXpr;

/// <summary>Decodes the Xenos texture formats an XPR2 texture can carry: endian swap, untiling or pitch removal, texel decoding, then the fetch constant's destination selection.</summary>
/// <remarks>
/// Format codes and the fetch constant layout are xenia's <c>xenos.h</c>; CTX1 follows xenia's
/// <c>texture_load_ctx1.cs.xesl</c> and <c>pixel_formats.xesli</c> (BSD-3-Clause). Components are
/// numbered from the least significant bits of an element after the endian swap; a format with
/// fewer than four components repeats its last one into the rest, as xenia describes the hardware.
/// </remarks>
internal static class XenosFormats {

  public const int K8 = 2;
  public const int K1555 = 3;
  public const int K565 = 4;
  public const int K8888 = 6;
  public const int K8A = 8;
  public const int K8B = 9;
  public const int K88 = 10;
  public const int K4444 = 15;
  public const int Dxt1 = 18;
  public const int Dxt23 = 19;
  public const int Dxt45 = 20;
  public const int Dxn = 49;
  public const int Dxt5A = 59;
  public const int Ctx1 = 60;

  /// <summary>Destination selection X, Y, Z, W: the identity.</summary>
  public const int SWIZZLE_XYZW = 0 | 1 << 3 | 2 << 6 | 3 << 9;

  /// <summary>Destination selection Z, Y, X, W, which D3D uses for its A8R8G8B8 on this console.</summary>
  public const int SWIZZLE_ZYXW = 2 | 1 << 3 | 0 << 6 | 3 << 9;

  /// <summary>Bytes a block (a texel, or 4x4 texels for compressed formats), block side, and components; 0 bytes for a format not supported.</summary>
  public static (int Bytes, int Side, int Components) Layout(int format) => format switch {
    K8 or K8A or K8B => (1, 1, 1),
    K1555 or K4444 => (2, 1, 4),
    K565 => (2, 1, 3),
    K88 => (2, 1, 2),
    K8888 => (4, 1, 4),
    Dxt1 => (8, 4, 4),
    Dxt23 or Dxt45 => (16, 4, 4),
    Dxn => (16, 4, 2),
    Dxt5A => (8, 4, 1),
    Ctx1 => (8, 4, 2),
    _ => (0, 0, 0),
  };

  public static string Name(int format) => format switch {
    K8 => "8", K8A => "8_A", K8B => "8_B", K1555 => "1_5_5_5", K4444 => "4_4_4_4", K565 => "5_6_5", K88 => "8_8",
    K8888 => "8_8_8_8", Dxt1 => "DXT1", Dxt23 => "DXT2_3", Dxt45 => "DXT4_5", Dxn => "DXN", Dxt5A => "DXT5A", Ctx1 => "CTX1",
    _ => $"format {format}",
  };

  /// <summary>Stored bytes per row of blocks of a linear texture: the pitch in blocks, rounded up to 256 bytes.</summary>
  public static long LinearRowBytes(XenosTexture texture) {
    var (bytes, side, _) = Layout(texture.Format);
    var pitchBlocks = Math.Max((texture.Pitch + side - 1) / side, (texture.Width + side - 1) / side);
    return ((long)pitchBlocks * bytes + 255) / 256 * 256;
  }

  /// <summary>The pitch in blocks a tiled texture is laid out with.</summary>
  public static int TiledPitchBlocks(XenosTexture texture) {
    var (_, side, _) = Layout(texture.Format);
    return Math.Max((texture.Pitch + side - 1) / side, (texture.Width + side - 1) / side);
  }

  /// <summary>Bytes the top level occupies from its base address.</summary>
  public static long TopLevelSize(XenosTexture texture) {
    var (bytes, side, _) = Layout(texture.Format);
    var heightBlocks = (texture.Height + side - 1) / side;
    if (texture.IsTiled)
      return XenosTiling.TiledSize(TiledPitchBlocks(texture), heightBlocks, bytes);

    var widthBlocks = (texture.Width + side - 1) / side;
    return LinearRowBytes(texture) * (heightBlocks - 1) + (long)widthBlocks * bytes;
  }

  /// <summary>The bytes actually read from a tiled level: the end of the furthest visible block, as a texture may be stored without the padding of its last macro tiles.</summary>
  public static long TiledExtent(XenosTexture texture) {
    var (bytes, side, _) = Layout(texture.Format);
    return XenosTiling.Extent((texture.Width + side - 1) / side, (texture.Height + side - 1) / side, TiledPitchBlocks(texture), bytes);
  }

  public static void SwapEndian(Span<byte> data, int endian) {
    switch (endian) {
      case 1:
        for (var i = 0; i + 1 < data.Length; i += 2)
          (data[i], data[i + 1]) = (data[i + 1], data[i]);
        break;
      case 2:
        for (var i = 0; i + 3 < data.Length; i += 4)
          (data[i], data[i + 1], data[i + 2], data[i + 3]) = (data[i + 3], data[i + 2], data[i + 1], data[i]);
        break;
      case 3:
        for (var i = 0; i + 3 < data.Length; i += 4)
          (data[i], data[i + 1], data[i + 2], data[i + 3]) = (data[i + 2], data[i + 3], data[i], data[i + 1]);
        break;
    }
  }

  public static RawImage Decode(XenosTexture texture) {
    var format = texture.Format;
    var (bytes, side, components) = Layout(format);
    if (bytes == 0)
      throw new NotSupportedException($"XPR2 texture format {Name(format)} is not supported.");

    var (width, height) = (texture.Width, texture.Height);
    var widthBlocks = (width + side - 1) / side;
    var heightBlocks = (height + side - 1) / side;
    var needed = texture.IsTiled ? Math.Min(TopLevelSize(texture), texture.Data.Length) : TopLevelSize(texture);
    if (texture.IsTiled && needed < TopLevelSize(texture) && TiledExtent(texture) > texture.Data.Length)
      throw new InvalidDataException("XPR2 texture data is shorter than its tiled top level.");

    if (texture.Data.Length < needed)
      throw new InvalidDataException("XPR2 texture data is shorter than its top level.");

    // The swap works on the stored words, before the blocks are moved.
    var stored = texture.Data.AsSpan(0, (int)needed).ToArray();
    SwapEndian(stored, texture.Endian);

    byte[] blocks;
    if (texture.IsTiled)
      blocks = XenosTiling.Untile(stored, widthBlocks, heightBlocks, TiledPitchBlocks(texture), bytes);
    else {
      blocks = new byte[widthBlocks * heightBlocks * bytes];
      var row = (int)LinearRowBytes(texture);
      for (var y = 0; y < heightBlocks; ++y)
        stored.AsSpan(y * row, widthBlocks * bytes).CopyTo(blocks.AsSpan(y * widthBlocks * bytes));
    }

    // Components x, y, z, w per texel, then replaced by the destination selection in place.
    var texels = new byte[width * height * 4];
    switch (format) {
      case Dxt1: Bc1Decoder.DecodeImage(blocks, width, height, texels); break;
      case Dxt23: Bc2Decoder.DecodeImage(blocks, width, height, texels); break;
      case Dxt45: Bc3Decoder.DecodeImage(blocks, width, height, texels); break;
      case Dxn: Bc5Decoder.DecodeImage(blocks, width, height, texels); break;
      case Dxt5A: Bc4Decoder.DecodeImage(blocks, width, height, texels); break;
      case Ctx1: _DecodeCtx1(blocks, width, height, texels); break;
      default:
        for (var i = 0; i < width * height; ++i)
          _Unpack(format, blocks.AsSpan(i * bytes, bytes), texels.AsSpan(i * 4, 4));
        break;
    }

    var swizzle = texture.Swizzle;
    Span<byte> source = stackalloc byte[6];
    for (var i = 0; i < width * height; ++i) {
      for (var c = 0; c < 4; ++c)
        source[c] = texels[i * 4 + Math.Min(c, components - 1)];

      source[4] = 0;
      source[5] = 255;
      for (var c = 0; c < 4; ++c) {
        var select = (swizzle >> (3 * c)) & 7;
        texels[i * 4 + c] = source[select > 5 ? 5 : select];
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = texels };
  }

  private static void _Unpack(int format, ReadOnlySpan<byte> element, Span<byte> xyzw) {
    static byte Five(int v) => (byte)(v << 3 | v >> 2);
    switch (format) {
      case K8 or K8A or K8B:
        xyzw[0] = element[0];
        break;
      case K88:
        xyzw[0] = element[0];
        xyzw[1] = element[1];
        break;
      case K8888:
        element[..4].CopyTo(xyzw);
        break;
      case K565: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(element);
        xyzw[0] = Five(v & 0x1F);
        xyzw[1] = (byte)((v >> 5 & 0x3F) << 2 | (v >> 5 & 0x3F) >> 4);
        xyzw[2] = Five(v >> 11);
        break;
      }
      case K1555: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(element);
        xyzw[0] = Five(v & 0x1F);
        xyzw[1] = Five(v >> 5 & 0x1F);
        xyzw[2] = Five(v >> 10 & 0x1F);
        xyzw[3] = (v & 0x8000) != 0 ? (byte)255 : (byte)0;
        break;
      }
      case K4444: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(element);
        for (var c = 0; c < 4; ++c)
          xyzw[c] = (byte)((v >> (4 * c) & 0xF) * 17);
        break;
      }
    }
  }

  /// <summary>
  /// CTX1: two 8:8 end points in the first word (x in the high byte of each 16-bit half, the first
  /// end point in the low half), then 2-bit codes in the second word, row by row from the low bits.
  /// Code 0 is the first end point, 1 the second, 2 and 3 their 2:1 and 1:2 mixes, rounded down.
  /// </summary>
  internal static void DecodeCtx1Block(ReadOnlySpan<byte> block, Span<byte> xyzw) {
    var ends = BinaryPrimitives.ReadUInt32LittleEndian(block);
    var codes = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
    int x0 = (int)(ends >> 8) & 0xFF, y0 = (int)ends & 0xFF;
    int x1 = (int)(ends >> 24), y1 = (int)(ends >> 16) & 0xFF;
    for (var i = 0; i < 16; ++i) {
      var code = (int)(codes >> (2 * i)) & 3;
      var (w0, w1) = code switch { 0 => (3, 0), 1 => (0, 3), 2 => (2, 1), _ => (1, 2) };
      xyzw[i * 4] = (byte)((w0 * x0 + w1 * x1) / 3);
      xyzw[i * 4 + 1] = (byte)((w0 * y0 + w1 * y1) / 3);
      xyzw[i * 4 + 2] = 0;
      xyzw[i * 4 + 3] = 255;
    }
  }

  private static void _DecodeCtx1(ReadOnlySpan<byte> blocks, int width, int height, Span<byte> output) {
    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    Span<byte> pixels = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        DecodeCtx1Block(blocks.Slice((by * blocksX + bx) * 8, 8), pixels);
        for (var py = 0; py < 4 && by * 4 + py < height; ++py)
          for (var px = 0; px < 4 && bx * 4 + px < width; ++px)
            pixels.Slice((py * 4 + px) * 4, 4).CopyTo(output[((((by * 4 + py) * width) + bx * 4 + px) * 4)..]);
      }
  }
}
