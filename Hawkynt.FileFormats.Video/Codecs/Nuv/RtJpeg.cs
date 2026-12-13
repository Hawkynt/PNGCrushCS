using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.H263;

namespace FileFormat.Codecs.Nuv;

/// <summary>RTJPEG block syntax and reconstruction, independent of packet and container framing.</summary>
/// <remarks>Block decoder adapted from FFmpeg libavcodec/rtjpeg.c, copyright 2006 Reimar Doeffinger,
/// LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.Nuv.txt.</remarks>
internal static class RtJpeg {
  private static readonly byte[] _Scan = [
    0, 8, 1, 2, 9, 16, 24, 17, 10, 3, 4, 11, 18, 25, 32, 40,
    33, 26, 19, 12, 5, 6, 13, 20, 27, 34, 41, 48, 56, 49, 42, 35,
    28, 21, 14, 7, 15, 22, 29, 36, 43, 50, 57, 58, 51, 44, 37, 30,
    23, 31, 38, 45, 52, 59, 60, 53, 46, 39, 47, 54, 61, 62, 55, 63,
  ];

  private static readonly byte[] _Luma = [
    16,11,10,16,24,40,51,61, 12,12,14,19,26,58,60,55,
    14,13,16,24,40,57,69,56, 14,17,22,29,51,87,80,62,
    18,22,37,56,68,109,103,77, 24,35,55,64,81,104,113,92,
    49,64,78,87,103,121,120,101, 72,92,95,98,112,100,103,99,
  ];
  private static readonly byte[] _Chroma = [
    17,18,24,47,99,99,99,99, 18,21,26,66,99,99,99,99,
    24,26,56,99,99,99,99,99, 47,66,99,99,99,99,99,99,
    99,99,99,99,99,99,99,99, 99,99,99,99,99,99,99,99,
    99,99,99,99,99,99,99,99, 99,99,99,99,99,99,99,99,
  ];

  internal static byte[] FixedQuantizers() {
    var data = new byte[512];
    for (var i = 0; i < 128; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), 8);
    return data;
  }

  internal static uint[] ReadQuantizers(ReadOnlySpan<byte> data) {
    if (data.Length < 512)
      throw new InvalidDataException("RTJPEG needs 128 little-endian quantizers.");
    var quant = new uint[128];
    for (var i = 0; i < quant.Length; ++i)
      quant[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
    return quant;
  }

  internal static uint[] QualityQuantizers(int quality) {
    var quant = new uint[128];
    for (var i = 0; i < 64; ++i) {
      quant[i] = (uint)(_Luma[i] * 128 / Math.Max(quality, 1));
      quant[i + 64] = (uint)(_Chroma[i] * 128 / Math.Max(quality, 1));
    }
    return quant;
  }

  internal static void Decode(ReadOnlySpan<byte> data, Span<byte> pixels, int width, int height, uint[] quant) {
    if (width < 16 || height < 16)
      throw new InvalidDataException("RTJPEG needs at least one 16x16 macroblock.");
    var bits = new H263BitReader(data);
    var luma = width * height;
    var cw = width / 2;
    for (var y = 0; y + 16 <= height; y += 16)
      for (var x = 0; x + 16 <= width; x += 16) {
        _DecodeBlock(ref bits, pixels, y * width + x, width, quant.AsSpan(0, 64));
        _DecodeBlock(ref bits, pixels, y * width + x + 8, width, quant.AsSpan(0, 64));
        _DecodeBlock(ref bits, pixels, (y + 8) * width + x, width, quant.AsSpan(0, 64));
        _DecodeBlock(ref bits, pixels, (y + 8) * width + x + 8, width, quant.AsSpan(0, 64));
        var chroma = y / 2 * cw + x / 2;
        _DecodeBlock(ref bits, pixels, luma + chroma, cw, quant.AsSpan(64));
        _DecodeBlock(ref bits, pixels, luma + luma / 4 + chroma, cw, quant.AsSpan(64));
      }
  }

  private static void _DecodeBlock(ref H263BitReader bits, Span<byte> pixels, int offset, int stride, ReadOnlySpan<uint> quant) {
    var dc = bits.ReadBits(8);
    if (dc == 255)
      return;
    Span<int> block = stackalloc int[64];
    block.Clear();
    var index = bits.ReadBits(6);
    ReadOnlySpan<int> sizes = [2, 4, 8];
    foreach (var size in sizes) {
      while (index > 0) {
        var value = bits.ReadBits(size);
        var sign = 1 << (size - 1);
        value = (value ^ sign) - sign;
        if (size != 8 && value == -sign)
          break;
        var position = _Scan[index--];
        block[position] = unchecked((short)(value * (long)quant[position]));
      }
      var alignment = size == 2 ? 4 : 8;
      if (size != 8)
        bits.ReadBits((-bits.BitPosition) & (alignment - 1));
    }
    block[0] = unchecked((short)(dc * (long)quant[0]));
    H263InverseDct.Transform(block);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        pixels[offset + y * stride + x] = (byte)Math.Clamp(block[y * 8 + x], 0, 255);
  }

  internal static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height) {
    var bits = new H263BitWriter();
    var luma = width * height;
    var cw = width / 2;
    for (var y = 0; y < height; y += 16)
      for (var x = 0; x < width; x += 16) {
        _EncodeBlock(bits, pixels, y * width + x, width);
        _EncodeBlock(bits, pixels, y * width + x + 8, width);
        _EncodeBlock(bits, pixels, (y + 8) * width + x, width);
        _EncodeBlock(bits, pixels, (y + 8) * width + x + 8, width);
        var chroma = y / 2 * cw + x / 2;
        _EncodeBlock(bits, pixels, luma + chroma, cw);
        _EncodeBlock(bits, pixels, luma + luma / 4 + chroma, cw);
      }
    return bits.ToArray();
  }

  private static void _EncodeBlock(H263BitWriter bits, ReadOnlySpan<byte> pixels, int offset, int stride) {
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    Span<int> levels = stackalloc int[64];
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        samples[y * 8 + x] = pixels[offset + y * stride + x];
    H263ForwardDct.Transform(samples, coefficients);
    levels[0] = Math.Clamp((int)Math.Round(coefficients[0] / 8), 0, 254);
    for (var i = 1; i < 64; ++i)
      levels[i] = Math.Clamp((int)Math.Round(coefficients[_Scan[i]] / 8), -128, 127);

    var index = 63;
    while (index > 0 && levels[index] == 0)
      --index;
    bits.Write(levels[0], 8);
    bits.Write(index, 6);
    ReadOnlySpan<int> sizes = [2, 4, 8];
    foreach (var size in sizes) {
      var sign = 1 << (size - 1);
      while (index > 0) {
        var value = levels[index];
        if (size != 8 && (value <= -sign || value >= sign)) {
          bits.Write(-sign, size);
          break;
        }
        bits.Write(value, size);
        --index;
      }
      var alignment = size == 2 ? 4 : 8;
      if (size != 8)
        bits.Write(0, (-bits.BitCount) & (alignment - 1));
    }
  }
}
