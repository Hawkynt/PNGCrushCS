using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>AMV's implicit baseline JPEG scan layout, shared by both directions.</summary>
internal static class AmvJpeg {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("AMV ");

  internal static readonly CodecTag AviTag = CodecTag.FromCharacters("AMVF");

  // FFmpeg libavcodec/sp5x.h: sp5x_qscale_five_quant_table, index 5 (Q60), in zigzag order.
  private static readonly int[] _LUMA = [
    13, 9, 10, 11, 10, 8, 13, 11, 10, 11, 14, 14, 13, 15, 19, 32,
    21, 19, 18, 18, 19, 39, 28, 30, 23, 32, 46, 41, 49, 48, 46, 41,
    45, 44, 51, 58, 74, 62, 51, 54, 70, 55, 44, 45, 64, 87, 65, 70,
    76, 78, 82, 83, 82, 50, 62, 90, 97, 90, 80, 96, 74, 81, 82, 79,
  ];

  private static readonly int[] _CHROMA = [
    14, 14, 14, 19, 17, 19, 38, 21, 21, 38, 79, 53, 45, 53, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
    79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79, 79,
  ];

  private static readonly int[][] _NATURAL = [_Natural(_LUMA), _Natural(_CHROMA)];

  private static int[] _Natural(int[] zigzag) {
    var result = new int[64];
    for (var i = 0; i < result.Length; ++i)
      result[JpegZigZag.Order[i]] = zigzag[i];
    return result;
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is < 1 or > 4096 || stream.Height is < 1 or > 4096)
      throw new NotSupportedException($"AMV video requires known dimensions from 1 to 4096 pixels; received {stream.Width}x{stream.Height}.");
  }

  private static readonly JpegQuantTable?[] _QUANT = [
    new() { TableId = 0, Values = _LUMA }, new() { TableId = 1, Values = _CHROMA }, null, null,
  ];

  private static readonly JpegHuffmanTable?[] _DC = [
    BaselineYuvScan.Table(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues),
    BaselineYuvScan.Table(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues),
    null, null,
  ];

  private static readonly JpegHuffmanTable?[] _AC = [
    BaselineYuvScan.Table(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues),
    BaselineYuvScan.Table(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues),
    null, null,
  ];

  private static readonly JpegFrameHeader _FRAME = new() {
    Precision = 8,
    Components = [
      new() { Id = 1, HSamplingFactor = 2, VSamplingFactor = 2, QuantTableId = 0 },
      new() { Id = 2, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 },
      new() { Id = 3, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 },
    ],
  };

  private static readonly JpegScanHeader _SCAN = new() { Components = [(1, 0, 0), (2, 1, 1), (3, 1, 1)], SpectralEnd = 63 };

  /// <summary>
  /// Reconstructs a validated packet's scan into padded planes as FFmpeg's <c>amv</c> decoder does:
  /// the implicit SP5X tables, FFmpeg's MJPEG dequantisation and its integer inverse DCT. FFmpeg
  /// copies everything between the packet's first and last two bytes as the scan and appends EOI.
  /// </summary>
  internal static void DecodeScan(ReadOnlySpan<byte> packet, int cols, int rows, byte[][] planes) {
    var data = new byte[packet.Length];
    packet[..^2].CopyTo(data);
    data[^2] = 0xFF;
    data[^1] = 0xD9;
    BaselineYuvScan.Decode("AMV video", data, 2, _FRAME, _SCAN, _QUANT, _DC, _AC, 0, null, planes, cols, rows, requireEoi: false);
  }

  internal static byte[] FlipRgb(byte[] pixels, int width, int height) {
    var stride = checked(width * 3);
    var result = new byte[checked(stride * height)];
    for (var y = 0; y < height; ++y)
      pixels.AsSpan(y * stride, stride).CopyTo(result.AsSpan((height - 1 - y) * stride, stride));
    return result;
  }

  internal static byte[] Encode(RawImage frame) {
    var jpeg = JpegManagedEncoder.Encode(FlipRgb(frame.ToRgb24(), frame.Width, frame.Height),
      frame.Width, frame.Height, 60, JpegMode.Baseline, JpegSubsampling.Chroma420,
      optimizeHuffman: false, isGrayscale: false, quantTablesNatural: _NATURAL);

    // All segments before SOS have a length field. Keep the entropy bytes (including stuffing)
    // and EOI verbatim, but replace the preceding JPEG headers with just SOI.
    var offset = 2;
    while (offset + 4 <= jpeg.Length && jpeg[offset] == 0xFF) {
      var marker = jpeg[offset + 1];
      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 2));
      if (length < 2 || length > jpeg.Length - offset - 2)
        break;
      offset += 2 + length;
      if (marker != 0xDA)
        continue;
      var packet = new byte[checked(jpeg.Length - offset + 2)];
      packet[0] = 0xFF;
      packet[1] = 0xD8;
      jpeg.AsSpan(offset).CopyTo(packet.AsSpan(2));
      return packet;
    }
    throw new InvalidDataException("AMV encoder did not produce a baseline JPEG scan.");
  }

  internal static void ValidatePacket(ReadOnlySpan<byte> packet, int width, int height) {
    if (packet.Length < 5 || packet[0] != 0xFF || packet[1] != 0xD8 ||
        packet[^2] != 0xFF || packet[^1] != 0xD9)
      throw new InvalidDataException("AMV packet requires SOI, entropy data and EOI.");

    var scan = packet[2..^2];
    var bytes = scan.Length;
    for (var i = 0; i < scan.Length; ++i) {
      if (scan[i] != 0xFF)
        continue;
      if (++i >= scan.Length || scan[i] != 0)
        throw new InvalidDataException("AMV scan contains an unexpected JPEG marker.");
      --bytes;
    }

    // Four Y blocks need at least six bits each, and each chroma block at least four.
    var mcus = ((width + 15) / 16) * ((height + 15) / 16);
    if (bytes < mcus * 4)
      throw new InvalidDataException("AMV scan is too short for the declared MCU grid.");
  }
}
