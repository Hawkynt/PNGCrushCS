using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Nitf;

/// <summary>Reads and writes the JPEG pictures in the blocks of an image (IC = C3, C5).</summary>
/// <remarks>
/// MIL-STD-188-198A lets a picture leave out its tables: the quantization is then one of five that the standard has,
/// and the Huffman codes are those of ITU-T T.81, annex K. An APP6 segment that starts with <c>NITF</c> says which
/// quantization that is, and what the bands of the picture are.
/// </remarks>
internal static class NitfJpeg {

  private const byte _APP6 = 0xE6;
  private const byte _DQT = 0xDB;
  private const byte _DHT = 0xC4;
  private const byte _SOS = 0xDA;
  private const byte _EOI = 0xD9;

  /// <summary>How long the segment of NITF is, without its length field.</summary>
  private const int _SEGMENT_LENGTH = 23;

  /// <summary>The five quantizations, from the coarsest to the finest, in the zigzag order of a DQT segment. Copied from GDAL's <c>jpgdataset.cpp</c> (MIT).</summary>
  private static readonly byte[][] _quantization = [
    [
      8, 72, 72, 72, 72, 72, 72, 72, 72, 72, 78, 74, 76, 74, 78, 89,
      81, 84, 84, 81, 89, 106, 93, 94, 99, 94, 93, 106, 129, 111, 108, 116,
      116, 108, 111, 129, 135, 128, 136, 145, 136, 128, 135, 155, 160, 177, 177, 160,
      155, 193, 213, 228, 213, 193, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
    ],
    [
      8, 36, 36, 36, 36, 36, 36, 36, 36, 36, 39, 37, 38, 37, 39, 45,
      41, 42, 42, 41, 45, 53, 47, 47, 50, 47, 47, 53, 65, 56, 54, 59,
      59, 54, 56, 65, 68, 64, 69, 73, 69, 64, 68, 78, 81, 89, 89, 81,
      78, 98, 108, 115, 108, 98, 130, 144, 144, 130, 178, 190, 178, 243, 243, 255,
    ],
    [
      8, 10, 10, 10, 10, 10, 10, 10, 10, 10, 11, 10, 11, 10, 11, 13,
      11, 12, 12, 11, 13, 15, 13, 13, 14, 13, 13, 15, 18, 16, 15, 16,
      16, 15, 16, 18, 19, 18, 19, 21, 19, 18, 19, 22, 23, 25, 25, 23,
      22, 27, 30, 32, 30, 27, 36, 40, 40, 36, 50, 53, 50, 68, 68, 91,
    ],
    [
      8, 7, 7, 7, 7, 7, 7, 7, 7, 7, 8, 7, 8, 7, 8, 9,
      8, 8, 8, 8, 9, 11, 9, 9, 10, 9, 9, 11, 13, 11, 11, 12,
      12, 11, 11, 13, 14, 13, 14, 15, 14, 13, 14, 16, 16, 18, 18, 16,
      16, 20, 22, 23, 22, 20, 26, 29, 29, 26, 36, 38, 36, 49, 49, 65,
    ],
    [
      4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 5,
      5, 5, 5, 5, 5, 6, 5, 5, 6, 5, 5, 6, 7, 6, 6, 6,
      6, 6, 6, 7, 8, 7, 8, 8, 8, 7, 8, 9, 9, 10, 10, 9,
      9, 11, 12, 13, 12, 11, 14, 16, 16, 14, 20, 21, 20, 27, 27, 36,
    ],
  ];

  /// <summary>Finds where the pictures begin, stepping over what is in their segments.</summary>
  public static List<long> Split(ReadOnlySpan<byte> data, int most) {
    var result = new List<long>();
    var position = 0;
    while (result.Count < most) {
      // Some files of NSIF have something in front of the first picture.
      var next = data[position..].IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
      if (next < 0)
        break;

      result.Add(position + next);
      if (result.Count == most)
        break;

      position = _EndOf(data, position + next);
    }

    return result;
  }

  /// <summary>Whether a marker stands alone, without a segment behind it.</summary>
  private static bool _IsAlone(byte marker) => marker is 0x01 or >= 0xD0 and <= 0xD8;

  private static int _EndOf(ReadOnlySpan<byte> data, int position) {
    position += 2;
    while (position + 1 < data.Length) {
      if (data[position] != 0xFF || data[position + 1] is 0x00 or 0xFF) {
        ++position;
        continue;
      }

      var marker = data[position + 1];
      position += 2;
      if (marker == _EOI)
        return position;
      if (_IsAlone(marker) || position + 2 > data.Length)
        continue;

      position = Math.Min(data.Length, position + (data[position] << 8 | data[position + 1]));
    }

    return data.Length;
  }

  /// <summary>Decodes a picture to samples of 8 to 16 bits, colours to red, green and blue.</summary>
  public static (int Width, int Height, ushort[][] Planes) Decode(ReadOnlySpan<byte> data, NitfImage image) {
    var (stream, isLuminance) = _Prepare(data, image);
    var decoded = JpegWidePlanes.Decode(stream);
    var planes = decoded.Planes;
    if (isLuminance && planes.Length == 3)
      _ToRgb(planes, decoded.Precision, decoded.Width, decoded.Height);

    return (decoded.Width, decoded.Height, planes);
  }

  /// <summary>Puts in the tables a picture leaves out, and finds out whether its bands are luminance and differences of colours.</summary>
  private static (byte[] Stream, bool IsLuminance) _Prepare(ReadOnlySpan<byte> data, NitfImage image) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("A block of the NITF image does not start with a JPEG picture.");

    var (hasQuantization, hasCodes, level) = (false, false, 0);
    int? colors = null;
    var isRgb = false;
    var position = 2;
    while (position + 4 <= data.Length) {
      if (data[position] != 0xFF || data[position + 1] is 0x00 or 0xFF) {
        ++position;
        continue;
      }

      var marker = data[position + 1];
      if (_IsAlone(marker)) {
        position += 2;
        continue;
      }

      var length = data[position + 2] << 8 | data[position + 3];
      if (marker == _EOI || length < 2 || position + 2 + length > data.Length)
        break;

      var body = data.Slice(position + 4, length - 2);
      switch (marker) {
        case _DQT: hasQuantization = true; break;
        case _DHT: hasCodes = true; break;
        case _APP6 when body.Length >= 18 && body.StartsWith("NITF\0"u8):
          level = body[16];
          colors = body[17];
          break;
        case 0xEE when body.Length >= 12 && body.StartsWith("Adobe"u8):
          isRgb = body[11] == 0;
          break;
        case >= 0xC0 and <= 0xCF when body.Length >= 15 && body[5] == 3:
          isRgb |= body[6] == 'R' && body[9] == 'G' && body[12] == 'B';
          break;
      }

      position += 2 + length;
      if (marker == _SOS)
        break;
    }

    // Without a segment of NITF, the usual meaning of three bands is that of JFIF.
    var isLuminance = colors switch { 1 => false, 2 => true, _ => !isRgb && image.Compression == NitfCompression.Jpeg };
    if (image.Compression == NitfCompression.LosslessJpeg)
      hasQuantization = true;
    if (hasQuantization && hasCodes)
      return (data.ToArray(), isLuminance);

    if (level == 0 && image.CompressionRate is ['0', '0', '.', >= '1' and <= '5' and var digit])
      level = digit - '0';

    using var result = new MemoryStream(data.Length + 1024);
    result.Write(data[..2]);
    if (!hasQuantization) {
      if (level is < 1 or > 5)
        throw new InvalidDataException("A JPEG picture of the NITF image has no quantization and does not say which one of the standard to take.");

      for (var i = 0; i < 4; ++i) {
        result.Write([0xFF, _DQT, 0, 67, (byte)i]);
        result.Write(_quantization[level - 1]);
      }
    }

    if (!hasCodes)
      for (var i = 0; i < 4; ++i) {
        _WriteCodes(result, i, JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
        _WriteCodes(result, 0x10 | i, JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
      }

    result.Write(data[2..]);
    return (result.ToArray(), isLuminance);
  }

  private static void _WriteCodes(MemoryStream target, int id, byte[] lengths, byte[] values) {
    var length = 3 + lengths.Length + values.Length;
    target.Write([0xFF, _DHT, (byte)(length >> 8), (byte)length, (byte)id]);
    target.Write(lengths);
    target.Write(values);
  }

  private static void _ToRgb(ushort[][] planes, int precision, int width, int height) {
    if (precision == 8) {
      var colors = JpegColorConverter.YCbCrToRgb(Array.ConvertAll(planes[0], static v => (byte)v), Array.ConvertAll(planes[1], static v => (byte)v), Array.ConvertAll(planes[2], static v => (byte)v), width, height);
      for (var i = 0; i < planes[0].Length; ++i)
        (planes[0][i], planes[1][i], planes[2][i]) = (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]);
      return;
    }

    var (center, most) = (1 << precision - 1, (1 << precision) - 1);
    for (var i = 0; i < planes[0].Length; ++i) {
      double y = planes[0][i], cb = planes[1][i] - center, cr = planes[2][i] - center;
      planes[0][i] = (ushort)Math.Clamp(Math.Round(y + 1.402 * cr), 0, most);
      planes[1][i] = (ushort)Math.Clamp(Math.Round(y - 0.344136286 * cb - 0.714136286 * cr), 0, most);
      planes[2][i] = (ushort)Math.Clamp(Math.Round(y + 1.772 * cb), 0, most);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  /// <summary>Encodes a block and puts the segment of NITF in it.</summary>
  public static byte[] Encode(byte[][] planes, int sampleSize, int width, int height, int blocksPerRow, int blocksPerColumn, int bits, int quality, bool isLossless) {
    var channels = planes.Length;
    byte[] encoded;
    if (isLossless) {
      var samples = new ushort[width * height * channels];
      for (var c = 0; c < channels; ++c)
        for (var i = 0; i < width * height; ++i)
          samples[i * channels + c] = sampleSize == 1 ? planes[c][i] : (ushort)(planes[c][i * 2] << 8 | planes[c][i * 2 + 1]);

      encoded = JpegLosslessEncoder.Encode(samples, width, height, channels, bits, 1, 0);
    } else {
      var samples = channels == 1 ? planes[0] : new byte[width * height * channels];
      if (channels > 1)
        for (var c = 0; c < channels; ++c)
          for (var i = 0; i < width * height; ++i)
            samples[i * channels + c] = planes[c][i];

      encoded = JpegWriter.LossyEncode(samples, width, height, quality, JpegMode.Baseline, JpegSubsampling.Chroma444, true, channels == 1);
    }

    // SOI, then the segment, in place of the one of JFIF.
    var rest = encoded.AsSpan(2);
    if (rest[0] == 0xFF && rest[1] == 0xE0)
      rest = rest[(2 + (rest[2] << 8 | rest[3]))..];

    var color = (byte)(channels == 1 ? 0 : 1);
    var stream = (byte)(channels == 1 ? 0 : isLossless ? 1 : 2);
    byte[] segment = [
      0xFF, _APP6, 0, _SEGMENT_LENGTH + 2, (byte)'N', (byte)'I', (byte)'T', (byte)'F', 0, 2, 0, (byte)(channels == 1 ? 'B' : 'P'),
      (byte)(blocksPerRow >> 8), (byte)blocksPerRow, (byte)(blocksPerColumn >> 8), (byte)blocksPerColumn,
      color, (byte)bits, 0, (byte)(isLossless ? 14 : 1), 0, stream, (byte)bits, 1, 1, 0, 0,
    ];
    return [0xFF, 0xD8, .. segment, .. rest];
  }
}
