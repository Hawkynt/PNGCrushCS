using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Panasonic RawFormat 7 (S1R pixel shift and its kin): plain packing, 9 pixels of 14 bits or 10 of 12 bits per 16 bytes.</summary>
/// <remarks>
/// The rows are read sixteen at a time and a last part-group of fewer than sixteen rows is left
/// zero, as LibRaw leaves it: on the cameras that have one (the DC-S5's 96-megapixel mode stores
/// 8018 rows) those rows lie in the masked border, and keeping LibRaw's answer there keeps every
/// sample comparable with it.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's <c>panasonicC7_load_raw</c> (decoders_libraw.cpp, LGPL-2.1).
/// </remarks>
internal static class PanasonicV7Decompressor {

  private const int _RowGroup = 16;

  /// <summary>Pixels in each 16-byte block.</summary>
  internal static int PixelsPerBlock(int bits) => bits == 14 ? 9 : 10;

  /// <summary>Bytes of the strip an image needs.</summary>
  internal static long Size(int width, int height, int bits) => (long)(width / PixelsPerBlock(bits)) * 16 * height;

  internal static ushort[] Decode(byte[] data, int offset, int width, int height, int bits) {
    if (bits is not (12 or 14))
      throw new InvalidDataException($"Panasonic v7 stores 12 or 14 bits per sample, not {bits}.");

    var perBlock = PixelsPerBlock(bits);
    if (width % perBlock != 0)
      throw new InvalidDataException($"A Panasonic v7 row of {width} pixels is not a whole number of {perBlock}-pixel blocks.");
    if (offset < 0 || offset + Size(width, height, bits) > data.Length)
      throw new InvalidDataException("The Panasonic v7 strip is truncated.");

    var output = new ushort[width * height];
    var position = offset;
    var decoded = height / _RowGroup * _RowGroup * width;
    for (var at = 0; at < decoded; at += perBlock, position += 16) {
      var block = data.AsSpan(position, 16);
      var pixels = output.AsSpan(at, perBlock);
      if (bits == 14)
        PanasonicBlocks.Unpack14(block, pixels);
      else
        PanasonicBlocks.Unpack12(block, pixels);
    }

    return output;
  }
}
