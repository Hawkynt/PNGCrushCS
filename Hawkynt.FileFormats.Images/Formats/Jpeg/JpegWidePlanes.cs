using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>
/// Decodes a JPEG to its component planes at the frame's own precision — 8 or 12 bits for DCT,
/// 2 to 16 for lossless — with no colour model applied, for containers (DICOM) that keep their own.
/// </summary>
/// <remarks>
/// The 12-bit DCT path is ITU-T T.81 extended sequential/progressive with Huffman or arithmetic
/// coding: the coefficients come from the shared entropy decoders and go through the islow inverse
/// DCT of the IJG library (jidctint.c, <c>BITS_IN_JSAMPLE == 12</c>: <c>PASS1_BITS</c> 1), level
/// shifted by 2048 and clamped to 0..4095.
/// </remarks>
internal static class JpegWidePlanes {

  /// <summary>The planes, each upsampled to the picture's size.</summary>
  internal sealed record Result(int Width, int Height, int Precision, ushort[][] Planes, bool Lossless);

  private const int _CONST_BITS = 13;
  private const int _PASS1_BITS = 1;
  private const long _FIX_0_298631336 = 2446;
  private const long _FIX_0_390180644 = 3196;
  private const long _FIX_0_541196100 = 4433;
  private const long _FIX_0_765366865 = 6270;
  private const long _FIX_0_899976223 = 7373;
  private const long _FIX_1_175875602 = 9633;
  private const long _FIX_1_501321110 = 12299;
  private const long _FIX_1_847759065 = 15137;
  private const long _FIX_1_961570560 = 16069;
  private const long _FIX_2_053119869 = 16819;
  private const long _FIX_2_562915447 = 20995;
  private const long _FIX_3_072711026 = 25172;

  public static Result Decode(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("Invalid JPEG signature.");

    var image = JpegMarkerParser.ParseAllMarkers(data);
    var frame = image.Frame;
    if (frame.Width == 0 || frame.Height == 0)
      throw new InvalidDataException("JPEG frame has zero dimensions.");

    if (frame.IsLossless) {
      var lossless = JpegLosslessDecoder.Decode(data, frame);
      var planes = new ushort[lossless.Samples.Length][];
      for (var c = 0; c < planes.Length; ++c)
        planes[c] = _Upsample(lossless.Samples[c], lossless.PlaneWidths[c], lossless.PlaneHeights[c], frame.Width, frame.Height);

      return new(frame.Width, frame.Height, frame.Precision, planes, true);
    }

    if (frame.Precision <= 8) {
      var bytes = JpegManagedDecoder.DecodeToPlanes(data);
      var planes = new ushort[bytes.Planes.Length][];
      for (var c = 0; c < planes.Length; ++c)
        planes[c] = Array.ConvertAll(bytes.Planes[c], b => (ushort)b);

      return new(bytes.Width, bytes.Height, 8, planes, false);
    }

    if (frame.Precision != 12)
      throw new NotSupportedException($"A DCT JPEG has 8 or 12 bits a sample, not {frame.Precision}.");

    var coefficients = JpegManagedDecoder.DecodeToCoefficients(data);
    return new(frame.Width, frame.Height, 12, _InverseTwelveBit(coefficients), false);
  }

  private static ushort[][] _InverseTwelveBit(JpegImage image) {
    var frame = image.Frame;
    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      maxH = Math.Max(maxH, comp.HSamplingFactor);
      maxV = Math.Max(maxV, comp.VSamplingFactor);
    }

    var result = new ushort[frame.Components.Length][];
    Span<long> workspace = stackalloc long[64];
    for (var ci = 0; ci < result.Length; ++ci) {
      var comp = frame.Components[ci];
      var data = image.ComponentData[ci];
      var table = image.QuantTables[comp.QuantTableId]
        ?? throw new InvalidDataException($"Missing quantization table {comp.QuantTableId} for component {comp.Id}.");

      var planeWidth = data.WidthInBlocks * 8;
      var plane = new ushort[checked(planeWidth * data.HeightInBlocks * 8)];
      for (var by = 0; by < data.HeightInBlocks; ++by)
        for (var bx = 0; bx < data.WidthInBlocks; ++bx) {
          var block = data.Coefficients.AsSpan((by * data.WidthInBlocks + bx) * 64, 64);
          _InverseBlock(block, table.Values, workspace, plane, by * 8 * planeWidth + bx * 8, planeWidth);
        }

      var actualW = (frame.Width * comp.HSamplingFactor + maxH - 1) / maxH;
      var actualH = (frame.Height * comp.VSamplingFactor + maxV - 1) / maxV;
      var cropped = new ushort[actualW * actualH];
      for (var y = 0; y < actualH; ++y)
        plane.AsSpan(y * planeWidth, actualW).CopyTo(cropped.AsSpan(y * actualW));

      result[ci] = _Upsample(cropped, actualW, actualH, frame.Width, frame.Height);
    }

    return result;
  }

  /// <summary>jidctint.c <c>jpeg_idct_islow</c> for 12-bit samples; coefficients and table in zigzag order.</summary>
  private static void _InverseBlock(ReadOnlySpan<short> coefficients, int[] quant, Span<long> ws, ushort[] output, int offset, int stride) {
    for (var i = 0; i < 64; ++i)
      ws[JpegZigZag.Order[i]] = (long)coefficients[i] * quant[i];

    for (var col = 0; col < 8; ++col) {
      if (ws[col + 8] == 0 && ws[col + 16] == 0 && ws[col + 24] == 0 && ws[col + 32] == 0
          && ws[col + 40] == 0 && ws[col + 48] == 0 && ws[col + 56] == 0) {
        var dc = ws[col] << _PASS1_BITS;
        for (var row = 0; row < 8; ++row)
          ws[col + row * 8] = dc;

        continue;
      }

      _Butterfly(ws[col], ws[col + 8], ws[col + 16], ws[col + 24], ws[col + 32], ws[col + 40], ws[col + 48], ws[col + 56],
        out var o0, out var o1, out var o2, out var o3, out var o4, out var o5, out var o6, out var o7);
      const int shift = _CONST_BITS - _PASS1_BITS;
      const long round = 1L << (shift - 1);
      ws[col] = (o0 + round) >> shift;
      ws[col + 8] = (o1 + round) >> shift;
      ws[col + 16] = (o2 + round) >> shift;
      ws[col + 24] = (o3 + round) >> shift;
      ws[col + 32] = (o4 + round) >> shift;
      ws[col + 40] = (o5 + round) >> shift;
      ws[col + 48] = (o6 + round) >> shift;
      ws[col + 56] = (o7 + round) >> shift;
    }

    for (var row = 0; row < 8; ++row) {
      var r = row * 8;
      var target = offset + row * stride;
      _Butterfly(ws[r], ws[r + 1], ws[r + 2], ws[r + 3], ws[r + 4], ws[r + 5], ws[r + 6], ws[r + 7],
        out var o0, out var o1, out var o2, out var o3, out var o4, out var o5, out var o6, out var o7);
      const int shift = _CONST_BITS + _PASS1_BITS + 3;
      output[target] = _Sample(o0, shift);
      output[target + 1] = _Sample(o1, shift);
      output[target + 2] = _Sample(o2, shift);
      output[target + 3] = _Sample(o3, shift);
      output[target + 4] = _Sample(o4, shift);
      output[target + 5] = _Sample(o5, shift);
      output[target + 6] = _Sample(o6, shift);
      output[target + 7] = _Sample(o7, shift);
    }
  }

  private static ushort _Sample(long value, int shift) => (ushort)Math.Clamp(((value + (1L << (shift - 1))) >> shift) + 2048, 0, 4095);

  /// <summary>The even/odd butterfly shared by both passes; outputs are scaled by 2^CONST_BITS.</summary>
  private static void _Butterfly(long i0, long i1, long i2, long i3, long i4, long i5, long i6, long i7,
    out long o0, out long o1, out long o2, out long o3, out long o4, out long o5, out long o6, out long o7) {
    var z1 = (i2 + i6) * _FIX_0_541196100;
    var tmp2 = z1 - i6 * _FIX_1_847759065;
    var tmp3 = z1 + i2 * _FIX_0_765366865;
    var tmp0 = (i0 + i4) << _CONST_BITS;
    var tmp1 = (i0 - i4) << _CONST_BITS;
    var tmp10 = tmp0 + tmp3;
    var tmp13 = tmp0 - tmp3;
    var tmp11 = tmp1 + tmp2;
    var tmp12 = tmp1 - tmp2;

    tmp0 = i7;
    tmp1 = i5;
    tmp2 = i3;
    tmp3 = i1;
    z1 = tmp0 + tmp3;
    var z2 = tmp1 + tmp2;
    var z3 = tmp0 + tmp2;
    var z4 = tmp1 + tmp3;
    var z5 = (z3 + z4) * _FIX_1_175875602;
    tmp0 *= _FIX_0_298631336;
    tmp1 *= _FIX_2_053119869;
    tmp2 *= _FIX_3_072711026;
    tmp3 *= _FIX_1_501321110;
    z1 *= -_FIX_0_899976223;
    z2 *= -_FIX_2_562915447;
    z3 = z3 * -_FIX_1_961570560 + z5;
    z4 = z4 * -_FIX_0_390180644 + z5;
    tmp0 += z1 + z3;
    tmp1 += z2 + z4;
    tmp2 += z2 + z3;
    tmp3 += z1 + z4;

    o0 = tmp10 + tmp3;
    o7 = tmp10 - tmp3;
    o1 = tmp11 + tmp2;
    o6 = tmp11 - tmp2;
    o2 = tmp12 + tmp1;
    o5 = tmp12 - tmp1;
    o3 = tmp13 + tmp0;
    o4 = tmp13 - tmp0;
  }

  /// <summary>A plane at the picture's size, each sample repeated over the pixels it covers.</summary>
  private static ushort[] _Upsample(ushort[] plane, int width, int height, int outWidth, int outHeight) {
    if (width == outWidth && height == outHeight)
      return plane;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("A JPEG component has no samples.");

    var result = new ushort[checked(outWidth * outHeight)];
    for (var y = 0; y < outHeight; ++y) {
      var sy = Math.Min(height - 1, (int)((long)y * height / outHeight));
      for (var x = 0; x < outWidth; ++x)
        result[y * outWidth + x] = plane[sy * width + Math.Min(width - 1, (int)((long)x * width / outWidth))];
    }

    return result;
  }
}
