using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Panasonic RawFormat 6 (the S1 generation): 11 pixels of 14 bits or 14 of 12 bits per 16 bytes.</summary>
/// <remarks>
/// Each 16-byte block, read from its last byte to its first, holds per colour a first value stored
/// whole and then steps; every third pixel is preceded by a 2-bit field that scales the steps of the
/// three after it. The decoded value is the stored one less 15, clamped at zero.
/// <para/>
/// The rows are read sixteen at a time and a last part-group of fewer than sixteen rows is left
/// zero, as LibRaw leaves it: on the cameras that have one (the DC-S5's 96-megapixel mode stores
/// 8018 rows) those rows lie in the masked border, and keeping LibRaw's answer there keeps every
/// sample comparable with it.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's <c>pana_cs6_page_decoder</c> and
/// <c>panasonicC6_load_raw</c> (decoders_libraw.cpp, LGPL-2.1).
/// </remarks>
internal static class PanasonicV6Decompressor {

  private const int _RowGroup = 16;

  /// <summary>Pixels in each 16-byte block.</summary>
  internal static int PixelsPerBlock(int bits) => bits == 12 ? 14 : 11;

  /// <summary>Bytes of the strip an image needs.</summary>
  internal static long Size(int width, int height, int bits) => (long)(width / PixelsPerBlock(bits)) * 16 * height;

  internal static ushort[] Decode(byte[] data, int offset, int width, int height, int bits) {
    if (bits is not (12 or 14))
      throw new InvalidDataException($"Panasonic v6 stores 12 or 14 bits per sample, not {bits}.");

    var perBlock = PixelsPerBlock(bits);
    if (width % perBlock != 0)
      throw new InvalidDataException($"A Panasonic v6 row of {width} pixels is not a whole number of {perBlock}-pixel blocks.");
    if (offset < 0 || offset + Size(width, height, bits) > data.Length)
      throw new InvalidDataException("The Panasonic v6 strip is truncated.");

    var twelve = bits == 12;
    var baseUnit = twelve ? 0x80u : 0x200u;
    var baseLimit = twelve ? 0x800u : 0x2000u;
    var valueLimit = twelve ? 0x3FFFu : 0xFFFFu;
    var mask = twelve ? 0xFFFu : 0x3FFFu;

    var output = new ushort[width * height];
    Span<uint> fields = stackalloc uint[18];
    Span<uint> first = stackalloc uint[2];
    Span<uint> last = stackalloc uint[2];
    var position = offset;
    var col = 0;
    var decodedRows = height / _RowGroup * _RowGroup;
    for (var block = 0; block < decodedRows * width / perBlock; ++block, position += 16) {
      var bytes = data.AsSpan(position, 16);
      if (twelve)
        _Fields12(bytes, fields);
      else
        _Fields14(bytes, fields);

      first.Clear();
      last.Clear();
      var field = 0;
      uint multiplier = 0, pixelBase = 0;
      for (var pixel = 0; pixel < perBlock; ++pixel) {
        if (pixel % 3 == 2) {
          var scale = fields[field++];
          if (scale == 3)
            scale = 4;
          pixelBase = baseUnit << (int)scale;
          multiplier = 1u << (int)scale;
        }

        var value = fields[field++];
        var parity = pixel & 1;
        if (first[parity] != 0) {
          value *= multiplier;
          if (pixelBase < baseLimit && last[parity] > pixelBase)
            value += last[parity] - pixelBase;
          last[parity] = value;
        } else {
          first[parity] = value;
          if (value != 0)
            last[parity] = value;
          else
            value = last[parity];
        }

        var sample = value - 0xF;
        output[col++] = (ushort)(sample <= valueLimit ? sample & valueLimit : (uint)((int)(value + 0x7FFFFFF1) >> 31) & mask);
      }
    }

    return output;
  }

  // The block read back to front: B[i] is the i-th byte from its end.
  private static void _Fields14(ReadOnlySpan<byte> bytes, Span<uint> f) {
    Span<uint> B = stackalloc uint[16];
    for (var i = 0; i < 16; ++i)
      B[i] = bytes[15 - i];

    f[0] = (B[0] << 6) | (B[1] >> 2);
    f[1] = (((B[1] & 0x3) << 12) | (B[2] << 4) | (B[3] >> 4)) & 0x3FFF;
    f[2] = (B[3] >> 2) & 0x3;
    f[3] = ((B[3] & 0x3) << 8) | B[4];
    f[4] = (B[5] << 2) | (B[6] >> 6);
    f[5] = ((B[6] & 0x3F) << 4) | (B[7] >> 4);
    f[6] = (B[7] >> 2) & 0x3;
    f[7] = ((B[7] & 0x3) << 8) | B[8];
    f[8] = ((B[9] << 2) & 0x3FC) | (B[10] >> 6);
    f[9] = ((B[10] << 4) | (B[11] >> 4)) & 0x3FF;
    f[10] = (B[11] >> 2) & 0x3;
    f[11] = ((B[11] & 0x3) << 8) | B[12];
    f[12] = (((B[13] << 2) & 0x3FC) | B[14] >> 6) & 0x3FF;
    f[13] = ((B[14] << 4) | (B[15] >> 4)) & 0x3FF;
  }

  private static void _Fields12(ReadOnlySpan<byte> bytes, Span<uint> f) {
    Span<uint> B = stackalloc uint[16];
    for (var i = 0; i < 16; ++i)
      B[i] = bytes[15 - i];

    f[0] = (B[0] << 4) | (B[1] >> 4);
    f[1] = (((B[1] & 0xF) << 8) | B[2]) & 0xFFF;
    f[2] = (B[3] >> 6) & 0x3;
    f[3] = ((B[3] & 0x3F) << 2) | (B[4] >> 6);
    f[4] = ((B[4] & 0x3F) << 2) | (B[5] >> 6);
    f[5] = ((B[5] & 0x3F) << 2) | (B[6] >> 6);
    f[6] = (B[6] >> 4) & 0x3;
    f[7] = ((B[6] & 0xF) << 4) | (B[7] >> 4);
    f[8] = ((B[7] & 0xF) << 4) | (B[8] >> 4);
    f[9] = ((B[8] & 0xF) << 4) | (B[9] >> 4);
    f[10] = (B[9] >> 2) & 0x3;
    f[11] = ((B[9] & 0x3) << 6) | (B[10] >> 2);
    f[12] = ((B[10] & 0x3) << 6) | (B[11] >> 2);
    f[13] = ((B[11] & 0x3) << 6) | (B[12] >> 2);
    f[14] = B[12] & 0x3;
    f[15] = B[13];
    f[16] = B[14];
    f[17] = B[15];
  }
}
