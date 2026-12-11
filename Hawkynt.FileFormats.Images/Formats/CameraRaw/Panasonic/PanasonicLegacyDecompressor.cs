using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>The uncompressed layouts of Panasonic's first .RAW files (DMC-FZ30, FZ50, LX1, FZ8, FZ18 and their kin).</summary>
/// <remarks>
/// Unpacked: one little-endian 16-bit word per sample, the 12 bits at the top. Packed: groups of ten
/// 12-bit samples in 15 bytes, least significant bits first, each group followed by one byte the
/// reader skips.
/// <para/>
/// Sourcing: rung 1, the layouts LibRaw reads these files with (<c>unpacked_load_raw</c> with a shift
/// of 4, <c>packed_load_raw</c> with the control-byte flag; LGPL-2.1), cross-checked against rawspeed's
/// Rw2Decoder (LGPL-2.1-or-later).
/// </remarks>
internal static class PanasonicLegacyDecompressor {

  internal static long UnpackedSize(int width, int height) => (long)width * height * 2;

  internal static long PackedSize(int width, int height) => (long)width * height * 8 / 5;

  internal static ushort[] DecodeUnpacked(byte[] data, int offset, int width, int height) {
    if (offset < 0 || offset + UnpackedSize(width, height) > data.Length)
      throw new InvalidDataException("The Panasonic unpacked strip is truncated.");

    var output = new ushort[width * height];
    for (var i = 0; i < output.Length; ++i)
      output[i] = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + i * 2)) >> 4);
    return output;
  }

  internal static ushort[] DecodePacked(byte[] data, int offset, int width, int height) {
    if (width % 10 != 0)
      throw new InvalidDataException($"A packed Panasonic row of {width} pixels is not a whole number of 10-pixel groups.");
    if (offset < 0 || offset + PackedSize(width, height) > data.Length)
      throw new InvalidDataException("The Panasonic packed strip is truncated.");

    var output = new ushort[width * height];
    var position = offset;
    for (var at = 0; at < output.Length; at += 10, position += 16) {
      var group = data.AsSpan(position, 15);
      for (var i = 0; i < 5; ++i) {
        var b = group.Slice(i * 3, 3);
        output[at + i * 2] = (ushort)(b[0] | (b[1] & 0xF) << 8);
        output[at + i * 2 + 1] = (ushort)(b[1] >> 4 | b[2] << 4);
      }
    }

    return output;
  }
}
