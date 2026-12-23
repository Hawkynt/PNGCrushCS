using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Tiff;

/// <summary>Greg Ward Larson's LogLuv encodings: SGILOG (34676) and SGILOG24 (34677).</summary>
/// <remarks>
/// Converted from libtiff's <c>tif_luv.c</c> and <c>uvcode.h</c> (Copyright 1997 Greg Ward Larson and
/// Silicon Graphics, Inc., under the libtiff permissive licence; see THIRD-PARTY-NOTICE.SgiLog.txt).
/// <para/>
/// LogL (photometric 32844) stores luminance alone as a sixteen-bit code: a sign bit and fifteen bits
/// of log2(Y) in 1/256 steps biased by 64. LogLuv (32845) adds chromaticity: under SGILOG as two
/// bytes of CIE (u′, v′) scaled by 410, under SGILOG24 as a ten-bit log luminance and a fourteen-bit
/// index into the table of chromaticity bins below. SGILOG codes each row as byte planes, most
/// significant first, each a run-length stream: a byte of 128 or more is a run of (byte − 126) copies
/// of the next byte, a smaller one is that many literal bytes. SGILOG24 is three bytes a pixel, uncoded.
/// <para/>
/// These decode to floating point, which is what the encodings are for: luminance Y in the units the
/// file was written in, and for LogLuv the XYZ triple libtiff hands out with SGILOGDATAFMT_FLOAT.
/// Encoding uses no dithering, so it is deterministic (libtiff's own default for SGILOG).
/// </remarks>
internal static class TiffSgiLog {

  internal const ushort CompressionSgiLog = 34676, CompressionSgiLog24 = 34677;
  internal const ushort PhotometricLogL = 32844, PhotometricLogLuv = 32845;

  private const double _Ln2 = 0.69314718055994530942;
  private const double _UNeutral = 0.210526316, _VNeutral = 0.473684211, _UvScale = 410.0;
  private const int _MinRun = 4;

  private const float _UvSquareSize = 0.003500f;
  private const int _UvDivisions = 16289;
  private const float _UvVStart = 0.016940f;
  private const int _UvRows = 163;

  /// <summary>Each v′ row of chromaticity bins: where u′ starts, how many bins, how many precede it (uvcode.h).</summary>
  private static readonly (float UStart, short Count, short Cumulative)[] _UvRow = [
    (0.247663f, 4, 0), (0.243779f, 6, 4), (0.241684f, 7, 10), (0.237874f, 9, 17),
    (0.235906f, 10, 26), (0.232153f, 12, 36), (0.228352f, 14, 48), (0.226259f, 15, 62),
    (0.222371f, 17, 77), (0.220410f, 18, 94), (0.214710f, 21, 112), (0.212714f, 22, 133),
    (0.210721f, 23, 155), (0.204976f, 26, 178), (0.202986f, 27, 204), (0.199245f, 29, 231),
    (0.195525f, 31, 260), (0.193560f, 32, 291), (0.189878f, 34, 323), (0.186216f, 36, 357),
    (0.186216f, 36, 393), (0.182592f, 38, 429), (0.179003f, 40, 467), (0.175466f, 42, 507),
    (0.172001f, 44, 549), (0.172001f, 44, 593), (0.168612f, 46, 637), (0.168612f, 46, 683),
    (0.163575f, 49, 729), (0.158642f, 52, 778), (0.158642f, 52, 830), (0.158642f, 52, 882),
    (0.153815f, 55, 934), (0.153815f, 55, 989), (0.149097f, 58, 1044), (0.149097f, 58, 1102),
    (0.142746f, 62, 1160), (0.142746f, 62, 1222), (0.142746f, 62, 1284), (0.138270f, 65, 1346),
    (0.138270f, 65, 1411), (0.138270f, 65, 1476), (0.132166f, 69, 1541), (0.132166f, 69, 1610),
    (0.126204f, 73, 1679), (0.126204f, 73, 1752), (0.126204f, 73, 1825), (0.120381f, 77, 1898),
    (0.120381f, 77, 1975), (0.120381f, 77, 2052), (0.120381f, 77, 2129), (0.112962f, 82, 2206),
    (0.112962f, 82, 2288), (0.112962f, 82, 2370), (0.107450f, 86, 2452), (0.107450f, 86, 2538),
    (0.107450f, 86, 2624), (0.107450f, 86, 2710), (0.100343f, 91, 2796), (0.100343f, 91, 2887),
    (0.100343f, 91, 2978), (0.095126f, 95, 3069), (0.095126f, 95, 3164), (0.095126f, 95, 3259),
    (0.095126f, 95, 3354), (0.088276f, 100, 3449), (0.088276f, 100, 3549), (0.088276f, 100, 3649),
    (0.088276f, 100, 3749), (0.081523f, 105, 3849), (0.081523f, 105, 3954), (0.081523f, 105, 4059),
    (0.081523f, 105, 4164), (0.074861f, 110, 4269), (0.074861f, 110, 4379), (0.074861f, 110, 4489),
    (0.074861f, 110, 4599), (0.068290f, 115, 4709), (0.068290f, 115, 4824), (0.068290f, 115, 4939),
    (0.068290f, 115, 5054), (0.063573f, 119, 5169), (0.063573f, 119, 5288), (0.063573f, 119, 5407),
    (0.063573f, 119, 5526), (0.057219f, 124, 5645), (0.057219f, 124, 5769), (0.057219f, 124, 5893),
    (0.057219f, 124, 6017), (0.050985f, 129, 6141), (0.050985f, 129, 6270), (0.050985f, 129, 6399),
    (0.050985f, 129, 6528), (0.050985f, 129, 6657), (0.044859f, 134, 6786), (0.044859f, 134, 6920),
    (0.044859f, 134, 7054), (0.044859f, 134, 7188), (0.040571f, 138, 7322), (0.040571f, 138, 7460),
    (0.040571f, 138, 7598), (0.040571f, 138, 7736), (0.036339f, 142, 7874), (0.036339f, 142, 8016),
    (0.036339f, 142, 8158), (0.036339f, 142, 8300), (0.032139f, 146, 8442), (0.032139f, 146, 8588),
    (0.032139f, 146, 8734), (0.032139f, 146, 8880), (0.027947f, 150, 9026), (0.027947f, 150, 9176),
    (0.027947f, 150, 9326), (0.023739f, 154, 9476), (0.023739f, 154, 9630), (0.023739f, 154, 9784),
    (0.023739f, 154, 9938), (0.019504f, 158, 10092), (0.019504f, 158, 10250), (0.019504f, 158, 10408),
    (0.016976f, 161, 10566), (0.016976f, 161, 10727), (0.016976f, 161, 10888), (0.016976f, 161, 11049),
    (0.012639f, 165, 11210), (0.012639f, 165, 11375), (0.012639f, 165, 11540), (0.009991f, 168, 11705),
    (0.009991f, 168, 11873), (0.009991f, 168, 12041), (0.009016f, 170, 12209), (0.009016f, 170, 12379),
    (0.009016f, 170, 12549), (0.006217f, 173, 12719), (0.006217f, 173, 12892), (0.005097f, 175, 13065),
    (0.005097f, 175, 13240), (0.005097f, 175, 13415), (0.003909f, 177, 13590), (0.003909f, 177, 13767),
    (0.002340f, 177, 13944), (0.002389f, 170, 14121), (0.001068f, 164, 14291), (0.001653f, 157, 14455),
    (0.000717f, 150, 14612), (0.001614f, 143, 14762), (0.000270f, 136, 14905), (0.000484f, 129, 15041),
    (0.001103f, 123, 15170), (0.001242f, 115, 15293), (0.001188f, 109, 15408), (0.001011f, 103, 15517),
    (0.000709f, 97, 15620), (0.000301f, 89, 15717), (0.002416f, 82, 15806), (0.003251f, 76, 15888),
    (0.003246f, 69, 15964), (0.004141f, 62, 16033), (0.005963f, 55, 16095), (0.008839f, 47, 16150),
    (0.010490f, 40, 16197), (0.016994f, 31, 16237), (0.023659f, 21, 16268),
  ];

  /// <summary>Decodes one strip or tile to little-endian floats: Y for LogL, X, Y and Z for LogLuv.</summary>
  public static byte[] Decode(byte[] raw, int width, int rows, bool logL, bool packed24) {
    var samples = logL ? 1 : 3;
    var output = new byte[(long)width * rows * samples * 4];
    var codes = new uint[width];
    var at = 0;
    var remaining = raw.Length;
    for (var row = 0; row < rows; ++row) {
      Array.Clear(codes);
      if (packed24) {
        if (logL)
          throw new InvalidDataException("SGILOG24 codes LogLuv only, not LogL.");
        if (remaining < width * 3)
          throw new InvalidDataException($"An SGILOG24 strip ends at row {row}.");
        for (var i = 0; i < width; ++i, at += 3)
          codes[i] = (uint)(raw[at] << 16 | raw[at + 1] << 8 | raw[at + 2]);
        remaining -= width * 3;
      } else
        _ReadPlanes(raw, ref at, ref remaining, codes, logL ? 8 : 24, row);

      var o = (long)row * width * samples * 4;
      for (var i = 0; i < width; ++i, o += samples * 4) {
        if (logL) {
          BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((int)o), (float)LogL16ToY((short)codes[i]));
          continue;
        }

        var (x, y, z) = packed24 ? LogLuv24ToXyz(codes[i]) : LogLuv32ToXyz(codes[i]);
        BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((int)o), x);
        BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((int)o + 4), y);
        BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((int)o + 8), z);
      }
    }

    return output;
  }

  /// <summary>Reads one row's byte planes, most significant first (LogL16Decode / LogLuvDecode32).</summary>
  private static void _ReadPlanes(byte[] raw, ref int at, ref int remaining, uint[] codes, int topShift, int row) {
    var count = codes.Length;
    for (var shift = topShift; shift >= 0; shift -= 8) {
      var i = 0;
      while (i < count && remaining > 0) {
        if (raw[at] >= 128) {
          if (remaining < 2)
            break;
          var run = raw[at++] + (2 - 128);
          var value = (uint)raw[at++] << shift;
          remaining -= 2;
          while (run-- != 0 && i < count)
            codes[i++] |= value;
        } else {
          var literal = (int)raw[at++];
          while (--remaining != 0 && literal-- != 0 && i < count)
            codes[i++] |= (uint)raw[at++] << shift;
        }
      }

      if (i != count)
        throw new InvalidDataException($"An SGILOG strip ends {count - i} pixels short at row {row}.");
    }
  }

  /// <summary>Encodes one strip or tile of little-endian floats (Y, or X Y Z) as SGILOG.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> floats, int width, int rows, bool logL) {
    var samples = logL ? 1 : 3;
    var output = new List<byte>(width * rows * samples * 2);
    var codes = new uint[width];
    for (var row = 0; row < rows; ++row) {
      for (var i = 0; i < width; ++i) {
        var at = ((row * width) + i) * samples * 4;
        if (logL)
          codes[i] = (uint)LogL16FromY(BinaryPrimitives.ReadSingleLittleEndian(floats[at..])) & 0xFFFF;
        else
          codes[i] = LogLuv32FromXyz(
            BinaryPrimitives.ReadSingleLittleEndian(floats[at..]),
            BinaryPrimitives.ReadSingleLittleEndian(floats[(at + 4)..]),
            BinaryPrimitives.ReadSingleLittleEndian(floats[(at + 8)..]));
      }

      _WritePlanes(codes, logL ? 8 : 24, output);
    }

    return [.. output];
  }

  /// <summary>Run-length codes one row's byte planes the way LogL16Encode / LogLuvEncode32 do.</summary>
  private static void _WritePlanes(uint[] codes, int topShift, List<byte> output) {
    var count = codes.Length;
    for (var shift = topShift; shift >= 0; shift -= 8) {
      var mask = 0xFFu << shift;
      var run = 0;
      for (var i = 0; i < count; i += run) {
        // Find the next run long enough to be worth coding.
        int start;
        for (start = i; start < count; start += run) {
          var value = codes[start] & mask;
          run = 1;
          while (run < 127 + 2 && start + run < count && (codes[start + run] & mask) == value)
            ++run;
          if (run >= _MinRun)
            break;
        }

        // A short run just before it is still coded as a run when it reaches it.
        if (start - i > 1 && start - i < _MinRun) {
          var value = codes[i] & mask;
          var j = i + 1;
          while ((codes[j++] & mask) == value)
            if (j == start) {
              output.Add((byte)(128 - 2 + j - i));
              output.Add((byte)(value >> shift));
              i = start;
              break;
            }
        }

        while (i < start) {
          var literal = Math.Min(start - i, 127);
          output.Add((byte)literal);
          while (literal-- > 0)
            output.Add((byte)(codes[i++] >> shift));
        }

        if (run >= _MinRun) {
          output.Add((byte)(128 - 2 + run));
          output.Add((byte)(codes[start] >> shift));
        } else
          run = 0;
      }
    }
  }

  /// <summary>Luminance from a sixteen-bit LogL code (LogL16toY).</summary>
  internal static double LogL16ToY(int p16) {
    var le = p16 & 0x7FFF;
    if (le == 0)
      return 0;
    var y = Math.Exp(_Ln2 / 256.0 * (le + 0.5) - _Ln2 * 64.0);
    return (p16 & 0x8000) == 0 ? y : -y;
  }

  /// <summary>A sixteen-bit LogL code from luminance, undithered (LogL16fromY).</summary>
  internal static int LogL16FromY(double y) {
    if (y >= 1.8371976e19)
      return 0x7FFF;
    if (y <= -1.8371976e19)
      return 0xFFFF;
    if (y > 5.4136769e-20)
      return (int)(256.0 * (Math.Log2(y) + 64.0));
    if (y < -5.4136769e-20)
      return ~0x7FFF | (int)(256.0 * (Math.Log2(-y) + 64.0));
    return 0;
  }

  /// <summary>Luminance from a ten-bit LogL code (LogL10toY).</summary>
  internal static double LogL10ToY(int p10) => p10 == 0 ? 0 : Math.Exp(_Ln2 / 64.0 * (p10 + 0.5) - _Ln2 * 12.0);

  /// <summary>The centre of a chromaticity bin (uv_decode); false for an index outside the table.</summary>
  private static bool _UvDecode(int c, out double u, out double v) {
    u = v = 0;
    if (c < 0 || c >= _UvDivisions)
      return false;

    var lower = 0;
    var upper = _UvRows;
    while (upper - lower > 1) {
      var middle = (lower + upper) >> 1;
      var offset = c - _UvRow[middle].Cumulative;
      if (offset > 0)
        lower = middle;
      else if (offset < 0)
        upper = middle;
      else {
        lower = middle;
        break;
      }
    }

    var ui = c - _UvRow[lower].Cumulative;
    u = (double)_UvRow[lower].UStart + (ui + 0.5) * (double)_UvSquareSize;
    v = (double)_UvVStart + (lower + 0.5) * (double)_UvSquareSize;
    return true;
  }

  /// <summary>XYZ from a 24-bit LogLuv pixel (LogLuv24toXYZ).</summary>
  internal static (float X, float Y, float Z) LogLuv24ToXyz(uint p) {
    var l = LogL10ToY((int)(p >> 14 & 0x3FF));
    if (l <= 0)
      return (0, 0, 0);

    if (!_UvDecode((int)(p & 0x3FFF), out var u, out var v)) {
      u = _UNeutral;
      v = _VNeutral;
    }

    return _Xyz(l, u, v);
  }

  /// <summary>XYZ from a 32-bit LogLuv pixel (LogLuv32toXYZ).</summary>
  internal static (float X, float Y, float Z) LogLuv32ToXyz(uint p) {
    var l = LogL16ToY((int)p >> 16);
    if (l <= 0)
      return (0, 0, 0);

    var u = 1.0 / _UvScale * ((p >> 8 & 0xFF) + 0.5);
    var v = 1.0 / _UvScale * ((p & 0xFF) + 0.5);
    return _Xyz(l, u, v);
  }

  private static (float X, float Y, float Z) _Xyz(double l, double u, double v) {
    var s = 1.0 / (6.0 * u - 16.0 * v + 12.0);
    var x = 9.0 * u * s;
    var y = 4.0 * v * s;
    return ((float)(x / y * l), (float)l, (float)((1.0 - x - y) / y * l));
  }

  /// <summary>A 32-bit LogLuv pixel from XYZ, undithered (LogLuv32fromXYZ).</summary>
  internal static uint LogLuv32FromXyz(float x, float y, float z) {
    var le = (uint)LogL16FromY(y) & 0xFFFFu;
    var s = (double)x + 15.0 * y + 3.0 * z;
    double u, v;
    if (le == 0 || !(s > 0)) {
      u = _UNeutral;
      v = _VNeutral;
    } else {
      u = 4.0 * x / s;
      v = 9.0 * y / s;
    }

    static uint Scale(double value)
      => !(value > 0) ? 0u : !(value < 256.0 / _UvScale) ? 255u : Math.Min((uint)(_UvScale * value), 255u);

    return le << 16 | Scale(u) << 8 | Scale(v);
  }

  /// <summary>
  /// libtiff's XYZ to RGB matrix for its eight-bit LogLuv output (XYZtoRGB24), which assumes CCIR-709
  /// primaries; used here without the gamma that function applies, so the result stays linear.
  /// </summary>
  private static readonly double[] _XyzToRgb = [
    2.690, -1.276, -0.414,
    -1.022, 1.978, 0.044,
    0.061, -0.224, 1.163,
  ];

  /// <summary>The inverse of <see cref="_XyzToRgb"/>, so that RGB written as LogLuv reads back as itself.</summary>
  private static readonly double[] _RgbToXyz = _Invert(_XyzToRgb);

  /// <summary>Turns little-endian XYZ float triples into linear RGB in place.</summary>
  internal static void XyzToRgb(byte[] data) => _Apply(data, _XyzToRgb);

  /// <summary>Turns little-endian linear RGB float triples into XYZ in place.</summary>
  internal static void RgbToXyz(byte[] data) => _Apply(data, _RgbToXyz);

  private static void _Apply(byte[] data, double[] m) {
    for (var i = 0; i + 12 <= data.Length; i += 12) {
      var span = data.AsSpan(i);
      double a = BinaryPrimitives.ReadSingleLittleEndian(span);
      double b = BinaryPrimitives.ReadSingleLittleEndian(span[4..]);
      double c = BinaryPrimitives.ReadSingleLittleEndian(span[8..]);
      BinaryPrimitives.WriteSingleLittleEndian(span, (float)(m[0] * a + m[1] * b + m[2] * c));
      BinaryPrimitives.WriteSingleLittleEndian(span[4..], (float)(m[3] * a + m[4] * b + m[5] * c));
      BinaryPrimitives.WriteSingleLittleEndian(span[8..], (float)(m[6] * a + m[7] * b + m[8] * c));
    }
  }

  private static double[] _Invert(double[] m) {
    var det = m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6]) + m[2] * (m[3] * m[7] - m[4] * m[6]);
    return [
      (m[4] * m[8] - m[5] * m[7]) / det, (m[2] * m[7] - m[1] * m[8]) / det, (m[1] * m[5] - m[2] * m[4]) / det,
      (m[5] * m[6] - m[3] * m[8]) / det, (m[0] * m[8] - m[2] * m[6]) / det, (m[2] * m[3] - m[0] * m[5]) / det,
      (m[3] * m[7] - m[4] * m[6]) / det, (m[1] * m[6] - m[0] * m[7]) / det, (m[0] * m[4] - m[1] * m[3]) / det,
    ];
  }
}
