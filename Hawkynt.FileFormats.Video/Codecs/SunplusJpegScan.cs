using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Converts between the SP5X reference packet profile and baseline JPEG framing.</summary>
/// <remarks>Adapted from FFmpeg sp5xdec.c and sp5x.h (LGPL-2.1-or-later); see the adjacent notice.</remarks>
internal static class SunplusJpegScan {
  private const int _PREFIX_SIZE = 14;

  // FFmpeg sp5x.h: quantizer index 5 (Q60), in JPEG zigzag order.
  private static ReadOnlySpan<byte> _Luma => [
    13, 9, 10, 11, 10, 8, 13, 11, 10, 11, 14, 14, 13, 15, 19, 32,
    21, 19, 18, 18, 19, 39, 28, 30, 23, 32, 46, 41, 49, 48, 46, 41,
    45, 44, 51, 58, 74, 62, 51, 54, 70, 55, 44, 45, 64, 87, 65, 70,
    76, 78, 82, 83, 82, 50, 62, 90, 97, 90, 80, 96, 74, 81, 82, 79,
  ];

  private static ReadOnlySpan<byte> _Chroma => [
    14, 14, 14, 19, 17, 19, 38, 21, 21, 38, 79, 53, 45, 53, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
  ];

  public static void ValidateGeometry(int width, int height) {
    if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue
        || (long)width * height > 32_000_000)
      throw new NotSupportedException($"Sunplus JPEG geometry {width}x{height} exceeds the supported JPEG dimensions or 32-megapixel allocation limit.");
  }

  public static int[][] QuantTablesNatural() {
    var luma = new int[64];
    var chroma = new int[64];
    for (var i = 0; i < 64; ++i) {
      luma[JpegZigZag.Order[i]] = _Luma[i];
      chroma[JpegZigZag.Order[i]] = _Chroma[i];
    }
    return [luma, chroma];
  }

  public static byte[] ToJpeg(ReadOnlySpan<byte> packet, int width, int height) {
    ValidateGeometry(width, height);
    if (packet.Length <= _PREFIX_SIZE)
      throw new InvalidDataException("Sunplus JPEG packet has no entropy scan after its 14-byte prefix.");

    var scan = packet[_PREFIX_SIZE..];
    using var jpeg = new MemoryStream(checked(600 + scan.Length));
    jpeg.Write([0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x84, 0x00]);
    jpeg.Write(_Luma);
    jpeg.WriteByte(1);
    jpeg.Write(_Chroma);
    jpeg.Write([0xFF, 0xC4, 0x01, 0xA2]);
    _WriteHuffman(jpeg, 0x00, JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
    _WriteHuffman(jpeg, 0x01, JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues);
    _WriteHuffman(jpeg, 0x10, JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
    _WriteHuffman(jpeg, 0x11, JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues);
    Span<byte> sof = [0xFF, 0xC0, 0, 17, 8, 0, 0, 0, 0, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];
    BinaryPrimitives.WriteUInt16BigEndian(sof[5..], (ushort)height);
    BinaryPrimitives.WriteUInt16BigEndian(sof[7..], (ushort)width);
    jpeg.Write(sof);
    jpeg.Write([0xFF, 0xDA, 0, 12, 3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0]);
    foreach (var value in scan) {
      jpeg.WriteByte(value);
      if (value == 0xFF)
        jpeg.WriteByte(0);
    }
    jpeg.Write([0xFF, 0xD9]);
    return jpeg.ToArray();
  }

  private static void _WriteHuffman(Stream jpeg, byte id, byte[] counts, byte[] values) {
    jpeg.WriteByte(id);
    jpeg.Write(counts);
    jpeg.Write(values);
  }

  /// <summary>Extracts the single baseline scan from the shared JPEG writer and removes byte stuffing.</summary>
  public static byte[] FromJpeg(ReadOnlySpan<byte> jpeg) {
    if (!jpeg.StartsWith(new byte[] { 0xFF, 0xD8 }))
      throw new InvalidDataException("Sunplus JPEG requires a baseline JPEG source.");
    var position = 2;
    while (position < jpeg.Length - 3) {
      if (jpeg[position++] != 0xFF)
        throw new InvalidDataException("Invalid JPEG marker before Sunplus scan.");
      var marker = jpeg[position++];
      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[position..]);
      if (length < 2 || length > jpeg.Length - position)
        throw new InvalidDataException("Invalid JPEG segment length before Sunplus scan.");
      position += length;
      if (marker != 0xDA)
        continue;

      using var packet = new MemoryStream();
      packet.Write(new byte[_PREFIX_SIZE]);
      while (position < jpeg.Length) {
        var value = jpeg[position++];
        if (value == 0xFF) {
          if (position == jpeg.Length)
            break;
          var next = jpeg[position++];
          if (next == 0xD9)
            return packet.ToArray();
          if (next != 0)
            throw new InvalidDataException("Sunplus JPEG requires a single scan without restart markers.");
        }
        packet.WriteByte(value);
      }
      break;
    }
    throw new InvalidDataException("Sunplus JPEG source has no complete scan.");
  }
}
