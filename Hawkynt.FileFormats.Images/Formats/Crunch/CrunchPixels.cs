using System;
using System.Buffers.Binary;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Crunch;

/// <summary>Decodes transcoded blocks to RGBA and undoes the channel layouts crunch stores some formats in.</summary>
/// <remarks>
/// The layouts are crnlib's <c>convert_image</c> conversions (<c>crn_image_utils.cpp</c>), as the
/// <c>crunch</c> tool applies them when it writes a picture: the DXT5 swizzles are moved back, YCoCg-like
/// CCxY returns to RGB, the normal-map formats get Z rebuilt from X and Y, and DXT5A is an alpha-only picture.
/// </remarks>
internal static class CrunchPixels {

  /// <summary>Chroma biases of CCxY; odd because they compensate the 5:6:5 endpoint packing.</summary>
  private const int _CB_BIAS = 123;
  private const int _CR_BIAS = 125;

  // Fixed-point YCbCr to RGB, 16 fractional bits (crnlib crn_color.h).
  private const int _R_CR = 91881;
  private const int _B_CB = 116130;
  private const int _G_CR = -46802;
  private const int _G_CB = -22554;

  public static byte[] Decode(CrunchFormat format, byte[] blocks, int width, int height) {
    var rgba = new byte[width * height * 4];
    switch (format) {
      case CrunchFormat.Dxt1:
        _DecodeDxt(blocks, width, height, rgba, 8, colorAt: 0, alpha: [], dxt1: true);
        break;
      case CrunchFormat.Dxt5:
      case CrunchFormat.Dxt5CCxY:
      case CrunchFormat.Dxt5xGxR:
      case CrunchFormat.Dxt5xGBR:
      case CrunchFormat.Dxt5AGBR:
        _DecodeDxt(blocks, width, height, rgba, 16, colorAt: 8, alpha: [(0, 3)], dxt1: false);
        break;
      case CrunchFormat.DxnXY:
        _DecodeDxt(blocks, width, height, rgba, 16, colorAt: -1, alpha: [(0, 0), (8, 1)], dxt1: false);
        break;
      case CrunchFormat.DxnYX:
        _DecodeDxt(blocks, width, height, rgba, 16, colorAt: -1, alpha: [(0, 1), (8, 0)], dxt1: false);
        break;
      case CrunchFormat.Dxt5A:
        _DecodeDxt(blocks, width, height, rgba, 8, colorAt: -1, alpha: [(0, 3)], dxt1: false);
        break;
      case CrunchFormat.Etc1:
      case CrunchFormat.Etc1S:
        Etc1Decoder.DecodeImage(blocks, width, height, rgba);
        break;
      case CrunchFormat.Etc2:
        Etc2Decoder.DecodeEtc2RgbImage(blocks, width, height, rgba);
        break;
      case CrunchFormat.Etc2A:
      case CrunchFormat.Etc2AS:
        Etc2Decoder.DecodeEtc2RgbaImage(blocks, width, height, rgba);
        break;
      default:
        throw new NotSupportedException($"Crunch format {format} has no pixel decoder.");
    }

    for (var i = 0; i < rgba.Length; i += 4) {
      var px = rgba.AsSpan(i, 4);
      switch (format) {
        case CrunchFormat.Dxt5CCxY: {
          int y = px[3], cb = px[0] - _CB_BIAS, cr = px[1] - _CR_BIAS;
          px[0] = _Clamp(y + ((_R_CR * cr + 32768) >> 16));
          px[1] = _Clamp(y + ((_G_CR * cr + _G_CB * cb + 32768) >> 16));
          px[2] = _Clamp(y + ((_B_CB * cb + 32768) >> 16));
          px[3] = 255;
          break;
        }
        case CrunchFormat.Dxt5xGxR:
          px[0] = px[3];
          px[2] = RebuildZ(px[0], px[1]);
          px[3] = 255;
          break;
        case CrunchFormat.Dxt5xGBR:
          px[0] = px[3];
          px[3] = 255;
          break;
        case CrunchFormat.Dxt5AGBR:
          (px[0], px[3]) = (px[3], px[0]);
          break;
        case CrunchFormat.DxnXY:
          px[2] = RebuildZ(px[0], px[1]);
          break;
        case CrunchFormat.DxnYX:
          px[2] = RebuildZ(px[0], px[1]);
          break;
      }
    }

    return rgba;
  }

  /// <summary>
  /// Decodes DXT colour and alpha elements the way crnlib does: 5:6:5 widened by bit replication,
  /// interpolants truncated (<c>dxt1_block::get_block_colors</c>, <c>dxt5_block::get_block_values</c>),
  /// the 3-colour mode honoured in every colour block, each alpha element written to its own channel.
  /// Channels no element writes stay 0, alpha 255.
  /// </summary>
  private static void _DecodeDxt(byte[] blocks, int width, int height, byte[] rgba, int blockSize, int colorAt, (int Offset, int Channel)[] alpha, bool dxt1) {
    for (var i = 3; i < rgba.Length; i += 4)
      rgba[i] = 255;
    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    Span<int> colors = stackalloc int[16];
    Span<int> values = stackalloc int[8];
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        var block = blocks.AsSpan((by * blocksX + bx) * blockSize, blockSize);
        if (colorAt >= 0)
          _ColorPalette(BinaryPrimitives.ReadUInt16LittleEndian(block[colorAt..]), BinaryPrimitives.ReadUInt16LittleEndian(block[(colorAt + 2)..]), colors);
        var colorSelectors = colorAt >= 0 ? BinaryPrimitives.ReadUInt32LittleEndian(block[(colorAt + 4)..]) : 0;
        for (var p = 0; p < 16; ++p) {
          var x = bx * 4 + (p & 3);
          var y = by * 4 + (p >> 2);
          if (x >= width || y >= height)
            continue;
          var px = rgba.AsSpan((y * width + x) * 4, 4);
          if (colorAt >= 0) {
            var s = (int)(colorSelectors >> (2 * p) & 3);
            px[0] = (byte)colors[s * 4];
            px[1] = (byte)colors[s * 4 + 1];
            px[2] = (byte)colors[s * 4 + 2];
            if (dxt1)
              px[3] = (byte)colors[s * 4 + 3];
          }

          foreach (var (offset, channel) in alpha) {
            _AlphaValues(block[offset], block[offset + 1], values);
            ulong bits = 0;
            for (var k = 0; k < 6; ++k)
              bits |= (ulong)block[offset + 2 + k] << (8 * k);
            px[channel] = (byte)values[(int)(bits >> (3 * p) & 7)];
          }
        }
      }
  }

  private static void _ColorPalette(int c0, int c1, Span<int> colors) {
    Span<int> a = [(c0 >> 11 & 31) << 3 | (c0 >> 13 & 7), (c0 >> 5 & 63) << 2 | (c0 >> 9 & 3), (c0 & 31) << 3 | (c0 >> 2 & 7)];
    Span<int> b = [(c1 >> 11 & 31) << 3 | (c1 >> 13 & 7), (c1 >> 5 & 63) << 2 | (c1 >> 9 & 3), (c1 & 31) << 3 | (c1 >> 2 & 7)];
    for (var c = 0; c < 3; ++c) {
      colors[c] = a[c];
      colors[4 + c] = b[c];
      colors[8 + c] = c0 > c1 ? (2 * a[c] + b[c]) / 3 : (a[c] + b[c]) >> 1;
      colors[12 + c] = c0 > c1 ? (a[c] + 2 * b[c]) / 3 : 0;
    }

    colors[3] = colors[7] = colors[11] = 255;
    colors[15] = c0 > c1 ? 255 : 0;
  }

  private static void _AlphaValues(int l, int h, Span<int> values) {
    values[0] = l;
    values[1] = h;
    if (l > h)
      for (var i = 1; i < 7; ++i)
        values[i + 1] = ((7 - i) * l + i * h) / 7;
    else {
      for (var i = 1; i < 5; ++i)
        values[i + 1] = ((5 - i) * l + i * h) / 5;
      values[6] = 0;
      values[7] = 255;
    }
  }

  /// <summary>Z of a unit normal from X and Y stored as 128 +- 127 (crnlib <c>regen_z</c>, single precision).</summary>
  public static byte RebuildZ(int x, int y) {
    var vx = Math.Clamp((x - 128.0f) * (1.0f / 127.0f), -1.0f, 1.0f);
    var vy = Math.Clamp((y - 128.0f) * (1.0f / 127.0f), -1.0f, 1.0f);
    var vz = MathF.Sqrt(Math.Clamp(1.0f - vx * vx - vy * vy, 0.0f, 1.0f));
    vz = vz * 127.0f + 128.0f;
    vz += vz < 128.0f ? -0.5f : 0.5f;
    return (byte)Math.Clamp((int)vz, 0, 255);
  }

  private static byte _Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
