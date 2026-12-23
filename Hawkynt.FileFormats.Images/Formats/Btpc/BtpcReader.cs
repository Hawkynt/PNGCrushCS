using System;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Btpc.Codec;

namespace FileFormat.Btpc;

/// <summary>Reads BTPC 5 files ("btpc 5.a" headers) as the reference dbtpc decodes them.</summary>
public static class BtpcReader {

  private const long _MAX_PIXELS = 1L << 26;
  private const int _SHIFT_BITS = 15;

  public static BtpcFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("BTPC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static BtpcFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static BtpcFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static bool _IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\v' or (byte)'\f';

  private static int _ReadInt(ReadOnlySpan<byte> data, ref int at) {
    while (at < data.Length && _IsSpace(data[at]))
      ++at;

    var negative = at < data.Length && data[at] == (byte)'-';
    if (negative || at < data.Length && data[at] == (byte)'+')
      ++at;

    var start = at;
    long value = 0;
    while (at < data.Length && data[at] is >= (byte)'0' and <= (byte)'9' && at - start < 10)
      value = value * 10 + data[at++] - '0';

    if (at == start)
      throw new InvalidDataException("BTPC header number is missing.");

    return (int)(negative ? -value : value);
  }

  /// <summary>Parses "btpc 5.a" + type code, rows and columns; returns the position after the newline that follows.</summary>
  internal static (int Channels, int Levels, int Coders, char Colour, int Rows, int Cols, int Position) ParseTypeLine(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !data.StartsWith("btpc 5."u8))
      throw new InvalidDataException("Not a BTPC 5 file.");

    var at = 7;
    while (at < data.Length && _IsSpace(data[at]))
      ++at;

    var start = at;
    while (at < data.Length && !_IsSpace(data[at]))
      ++at;

    var token = data[start..at];
    if (token.Length < 5 || token[0] != (byte)'a')
      throw new InvalidDataException("This BTPC 5 sub-version is not supported.");

    var channels = token[1] - '0';
    var levels = token[2] - '0';
    var coders = token[3] - '0';
    var colour = (char)token[4];
    var rows = _ReadInt(data, ref at);
    var cols = _ReadInt(data, ref at);
    if (at >= data.Length)
      throw new InvalidDataException("BTPC header is truncated.");

    ++at; // the newline after the column count
    if (channels is not (1 or 3) || levels is < 1 or > 9 || coders != BtpcDecoder.CoderCount || colour is not ('M' or 'G' or 'Y' or 'B' or 'C'))
      throw new InvalidDataException("BTPC header type code is not supported.");

    if (rows <= 0 || cols <= 0)
      throw new InvalidDataException($"BTPC image size {cols}x{rows} is invalid.");

    return (channels, levels, coders, colour, rows, cols, at);
  }

  public static BtpcFile FromSpan(ReadOnlySpan<byte> span) {
    var (channels, levels, _, colour, rows, cols, at) = ParseTypeLine(span);
    var data = span.ToArray();

    var commentStart = at;
    var i = 0;
    for (; i < 255 && at < data.Length; ++i)
      if (data[at++] == 0)
        break;

    var comment = Encoding.Latin1.GetString(data, commentStart, Math.Max(0, at - commentStart - (i < 255 ? 1 : 0)));
    var transform = new int[9];
    if (colour == 'Y') {
      for (var k = 0; k < 9; ++k)
        transform[k] = _ReadInt(data, ref at);

      ++at;
    }

    var spacing = new int[2 * levels + 1];
    var minValue = new int[3];
    var maxValue = new int[3];
    if (at + 2 * levels + 2 * channels + 2 > data.Length)
      throw new InvalidDataException("BTPC header is truncated.");

    for (var k = 1; k <= 2 * levels; ++k) {
      spacing[k] = data[at++];
      if (spacing[k] == 0)
        throw new InvalidDataException("BTPC quantizer spacing of zero.");
    }

    for (var k = 0; k < channels; ++k) {
      minValue[k] = data[at++];
      maxValue[k] = data[at++];
    }

    int overallMin = data[at++], overallMax = data[at++];

    var ymax = (int)((((long)rows + (1 << levels) - 1) >> levels) << levels);
    var xmax = (int)((((long)cols + (1 << (levels + 1)) - 1) >> (levels + 1)) << (levels + 1));
    if ((long)xmax * ymax > _MAX_PIXELS)
      throw new InvalidDataException($"BTPC image {cols}x{rows} is too large to decode.");

    var planes = new byte[3][];
    for (var k = 0; k < channels; ++k)
      planes[k] = new byte[xmax * ymax];

    if (channels == 1)
      planes[1] = planes[2] = planes[0];

    try {
      new BtpcDecoder(new(data, at), planes, xmax, ymax, channels).Decode(levels, spacing, overallMin, overallMax);
    } catch (IndexOutOfRangeException ex) {
      throw new InvalidDataException("BTPC data is corrupt.", ex);
    }

    if (colour == 'Y')
      _PcaToRgb(planes, transform, rows, cols, xmax, minValue, maxValue);

    if (colour is 'B' or 'C')
      for (var k = 0; k < channels; ++k)
        for (var y = 0; y < rows; ++y)
          for (var x = 0; x < cols; ++x) {
            ref var pel = ref planes[k][y * xmax + x];
            pel = (byte)(pel == 0 ? minValue[k] : maxValue[k]);
          }

    var pixels = new byte[(long)rows * cols * channels];
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x) {
        var src = y * xmax + x;
        if (channels == 1)
          pixels[y * cols + x] = planes[0][src];
        else {
          var o = (y * cols + x) * 3;
          pixels[o] = planes[1][src];
          pixels[o + 1] = planes[0][src];
          pixels[o + 2] = planes[2][src];
        }
      }

    return new() {
      Width = cols,
      Height = rows,
      Channels = channels,
      ColourType = colour,
      Quality = 100,
      Comment = comment,
      PixelData = pixels,
    };
  }

  /// <summary>Inverts the principal-component colour transform; component order is G, R, B.</summary>
  private static void _PcaToRgb(byte[][] planes, int[] t, int rows, int cols, int stride, int[] min, int[] max) {
    static int Clip(int v, int lo, int hi) {
      v = Math.Clamp(v, -256, 511);
      return v < lo ? lo : v < hi ? v : hi;
    }

    const long round = 1L << (_SHIFT_BITS - 1);
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x) {
        var at = y * stride + x;
        long g = planes[0][at], r = planes[1][at] - 128, b = planes[2][at] - 128;
        var ng = (t[0] * 2L * g + t[3] * 2L * r + t[6] * 2L * b + round) >> _SHIFT_BITS;
        var nr = (t[1] * 2L * g + t[4] * 2L * r + t[7] * 2L * b + round) >> _SHIFT_BITS;
        var nb = (t[2] * 2L * g + t[5] * 2L * r + t[8] * 2L * b + round) >> _SHIFT_BITS;
        planes[0][at] = (byte)Clip((int)Math.Clamp(ng, -256, 511), min[0], max[0]);
        planes[1][at] = (byte)Clip((int)Math.Clamp(nr, -256, 511), min[1], max[1]);
        planes[2][at] = (byte)Clip((int)Math.Clamp(nb, -256, 511), min[2], max[2]);
      }
  }
}
