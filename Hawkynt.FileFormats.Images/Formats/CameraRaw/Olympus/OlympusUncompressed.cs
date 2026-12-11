using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Reads the uncompressed sensor layouts older Olympus bodies wrote.</summary>
/// <remarks>
/// Converted from LibRaw 0.22.3's <c>unpacked_load_raw</c> and <c>packed_load_raw</c>
/// (src/decoders/generic.cpp, LGPL-2.1 or CDDL-1.0, see THIRD-PARTY-NOTICE.Olympus.txt), with the
/// flags LibRaw's identification chooses for ORF files spelled out as parameters.
/// </remarks>
internal static class OlympusUncompressed {

  /// <summary>
  /// Sixteen-bit words in the file's byte order, each shifted right — the E-1 and E-10 store their
  /// 12-bit (or 10-bit) samples at the top of the word.
  /// </summary>
  public static ushort[] Unpacked(byte[] data, int offset, int width, int height, bool littleEndian, int shift) {
    var count = (long)width * height;
    if (offset < 0 || offset + count * 2 > data.Length)
      throw new InvalidDataException("The Olympus sensor data runs past the end of the file.");

    var raw = new ushort[count];
    for (long i = 0; i < count; ++i) {
      var at = offset + i * 2;
      var word = littleEndian ? data[at] | data[at + 1] << 8 : data[at] << 8 | data[at + 1];
      raw[i] = (ushort)(word >> shift);
    }

    return raw;
  }

  /// <summary>
  /// Samples packed back to back, <paramref name="bits"/> each, as LibRaw's packed loader reads them.
  /// </summary>
  /// <param name="flags">
  /// LibRaw's load flags: bit 0 a padding byte after every ten samples, bit 1 rows stored as two
  /// interlaced fields, bit 2 the second field aligned to 2048 bytes, bits 3–4 the refill size
  /// (8 + those bits), bit 6 swapped sample pairs, bit 7 rows padded to an even byte count.
  /// Olympus' own 12-bit packing is flags 24: little-endian 32-bit words, read from the top down.
  /// </param>
  public static ushort[] Packed(byte[] data, int offset, int width, int height, int bits, int flags, bool compressedTag) {
    var raw = new ushort[(long)width * height];
    var position = (long)offset;
    var end = data.Length;

    var rowBytes = width * bits / 8;
    rowBytes += rowBytes & (flags >> 7);
    var rowSlack = rowBytes * 8 - width * bits;
    if ((flags & 1) != 0)
      rowBytes = rowBytes * 16 / 15;

    var bite = 8 + (flags & 24);
    var half = (height + 1) >> 1;
    var available = 0;
    ulong buffer = 0;

    for (var stored = 0; stored < height; ++stored) {
      var row = stored;
      if ((flags & 2) != 0 && (row = stored % half * 2 + stored / half) == 1 && (flags & 4) != 0) {
        available = 0;
        position = compressedTag ? offset - (-half * (long)rowBytes & -2048) : (data.Length >> 3) << 2;
      }

      if (position >= end)
        throw new InvalidDataException($"The Olympus sensor data ends at row {stored} of {height}; the file is truncated.");

      for (var col = 0; col < width; ++col) {
        for (available -= bits; available < 0; available += bite) {
          buffer <<= bite;
          for (var i = 0; i < bite; i += 8) {
            var at = position + i / 8;
            buffer |= (ulong)(at < end ? data[at] : 0) << i;
          }

          position += bite / 8;
        }

        var value = (int)((buffer << (64 - bits - available) >> (64 - bits)) & 0x7fffffff);
        var target = (long)row * width + (col ^ ((flags >> 6) & 1));
        if (target < raw.Length)
          raw[target] = (ushort)value;
        if ((flags & 1) != 0 && col % 10 == 9)
          ++position;
      }

      available -= rowSlack;
    }

    if (position > end + 8)
      throw new InvalidDataException("The Olympus sensor data runs past the end of the file.");

    return raw;
  }
}
