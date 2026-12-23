using System;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// Scaling, the 8x8 integer transform and sample reconstruction of RFC 9924, 6.3, and the encoder's
/// forward transform and quantisation.
/// </summary>
/// <remarks>
/// The inverse half is converted from FFmpeg's <c>apv_decode_transquant_c</c> (libavcodec/apv_dsp.c,
/// LGPL-2.1-or-later), which is a direct reading of 6.3.1 and 6.3.2, and is the half every decode is
/// compared through. The forward half is converted from OpenAPV's <c>oapv_tx</c> and
/// <c>oapv_quant</c> (src/oapv_tq.c, BSD-3-Clause), whose quantiser constants
/// (<c>oapv_quant_scale</c>, the 14-bit quantisation shift and the dead-zone offsets) it keeps exactly.
/// The forward path is not normative — any encoder is free to choose its coefficients — but taking the
/// reference encoder's keeps this one's output close to what the format's authors meant.
/// </remarks>
internal static class ApvTransform {

  /// <summary>transMatrix for nTbS 8, RFC 9924, Figure 25.</summary>
  internal static readonly int[] Matrix = [
    64, 64, 64, 64, 64, 64, 64, 64,
    89, 75, 50, 18, -18, -50, -75, -89,
    84, 35, -35, -84, -84, -35, 35, 84,
    75, -18, -89, -50, 50, 89, 18, -75,
    64, -64, -64, 64, 64, -64, -64, 64,
    50, -89, 18, 75, -75, -18, 89, -50,
    35, -84, 84, -35, -35, 84, -84, 35,
    18, -50, 75, -89, 89, -75, 50, -18,
  ];

  /// <summary>levelScale, RFC 9924, 6.3.1.</summary>
  internal static readonly int[] LevelScale = [40, 45, 51, 57, 64, 71];

  /// <summary>OpenAPV's <c>oapv_quant_scale</c>: 2^14 / levelScale, rounded, per qP mod 6.</summary>
  internal static readonly int[] QuantScale = [26214, 23302, 20560, 18396, 16384, 14769];

  /// <summary>OpenAPV's <c>QUANT_SHIFT</c>.</summary>
  private const int _QUANT_SHIFT = 14;

  /// <summary>OpenAPV's <c>MAX_TX_DYNAMIC_RANGE</c>.</summary>
  private const int _MAX_TX_DYNAMIC_RANGE = 15;

  /// <summary>
  /// The dead-zone offset OpenAPV quantises luma (and every component of RGB or four-component
  /// content) with, in 1/512ths of a step.
  /// </summary>
  internal const int LUMA_DEAD_ZONE = 212;

  /// <summary>The dead-zone offset OpenAPV quantises the chroma of YCbCr content with.</summary>
  internal const int CHROMA_DEAD_ZONE = 128;

  /// <summary>
  /// Combines a component's quantisation matrix with levelScale[qP % 6], as FFmpeg does once a tile
  /// component, leaving only the power-of-two part of the scale for each coefficient.
  /// </summary>
  internal static void ScaledMatrix(ReadOnlySpan<byte> matrix, int qp, Span<int> scaled) {
    var levelScale = LevelScale[qp % 6];
    for (var i = 0; i < 64; ++i)
      scaled[i] = matrix[i] * levelScale;
  }

  /// <summary>
  /// RFC 9924, 6.3: scales the coefficients of one block, transforms them and writes the
  /// reconstructed samples into <paramref name="plane"/>.
  /// </summary>
  /// <remarks>
  /// The arithmetic is FFmpeg's, wrap-around included: the product of coefficient, weight and
  /// <c>2^(qP / 6)</c> is formed in 32-bit unsigned arithmetic there, and only a stream no conformant
  /// encoder writes reaches a value where that differs from the RFC's unbounded integers. Following
  /// FFmpeg there means such a stream still decodes to what the oracle decodes it to.
  /// </remarks>
  internal static void Reconstruct(
    ReadOnlySpan<int> coefficients, ReadOnlySpan<int> scaledMatrix, int qpShift, int bitDepth,
    Span<ushort> plane, int offset, int stride) {
    Span<int> scaled = stackalloc int[64];
    Span<int> vertical = stackalloc int[64];

    // 6.3.1, with bdShift = BitDepth + 3 - 5 for the 8x8 transform.
    var scaleShift = bitDepth - 2;
    var rounding = 1u << (scaleShift - 1);
    var power = 1u << qpShift;
    for (var i = 0; i < 64; ++i) {
      var value = unchecked((int)((uint)(coefficients[i] * scaledMatrix[i]) * power + rounding)) >> scaleShift;
      scaled[i] = Math.Clamp(value, short.MinValue, short.MaxValue);
    }

    // 6.3.2.1: the columns first, then the intermediate renormalisation by 7 bits.
    for (var x = 0; x < 8; ++x)
      for (var i = 0; i < 8; ++i) {
        var sum = 0;
        for (var j = 0; j < 8; ++j)
          sum += Matrix[j * 8 + i] * scaled[j * 8 + x];
        vertical[i * 8 + x] = (sum + 64) >> 7;
      }

    // Then the rows, and 6.3's reconstruction: round off 20 - BitDepth bits and re-centre.
    var outputShift = 20 - bitDepth;
    var outputRounding = 1 << (outputShift - 1);
    var midpoint = 1 << (bitDepth - 1);
    var maximum = (1 << bitDepth) - 1;
    for (var y = 0; y < 8; ++y) {
      var row = plane.Slice(offset + y * stride, 8);
      for (var i = 0; i < 8; ++i) {
        var sum = 0;
        for (var j = 0; j < 8; ++j)
          sum += Matrix[j * 8 + i] * vertical[y * 8 + j];
        row[i] = (ushort)Math.Clamp(((sum + outputRounding) >> outputShift) + midpoint, 0, maximum);
      }
    }
  }

  /// <summary>
  /// The forward transform of one block of samples, OpenAPV's <c>oapv_trans</c>: rows first with a
  /// shift of BitDepth - 6, then columns with a shift of 9, each pass held to sixteen bits.
  /// </summary>
  internal static void Forward(ReadOnlySpan<ushort> plane, int offset, int stride, int bitDepth, Span<int> coefficients) {
    Span<int> residual = stackalloc int[64];
    Span<int> horizontal = stackalloc int[64];

    var midpoint = 1 << (bitDepth - 1);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        residual[y * 8 + x] = plane[offset + y * stride + x] - midpoint;

    var firstShift = bitDepth - 6;
    var firstRounding = 1 << (firstShift - 1);
    for (var y = 0; y < 8; ++y)
      for (var u = 0; u < 8; ++u) {
        var sum = 0;
        for (var x = 0; x < 8; ++x)
          sum += Matrix[u * 8 + x] * residual[y * 8 + x];
        horizontal[y * 8 + u] = (short)((sum + firstRounding) >> firstShift);
      }

    const int secondShift = 9;
    const int secondRounding = 1 << (secondShift - 1);
    for (var u = 0; u < 8; ++u)
      for (var v = 0; v < 8; ++v) {
        var sum = 0;
        for (var y = 0; y < 8; ++y)
          sum += Matrix[v * 8 + y] * horizontal[y * 8 + u];
        coefficients[v * 8 + u] = (short)((sum + secondRounding) >> secondShift);
      }
  }

  /// <summary>
  /// OpenAPV's per-coefficient quantiser weights for one component: <c>(QuantScale[qP % 6] * 16) / q_matrix</c>.
  /// </summary>
  internal static void QuantiserWeights(ReadOnlySpan<byte> matrix, int qp, Span<int> weights) {
    var scale = QuantScale[qp % 6] << 4;
    for (var i = 0; i < 64; ++i)
      weights[i] = scale / matrix[i];
  }

  /// <summary>OpenAPV's <c>oapv_quant</c>: a dead-zone quantiser, clipped to sixteen bits.</summary>
  internal static void Quantise(Span<int> coefficients, ReadOnlySpan<int> weights, int qp, int bitDepth, int deadZone) {
    var transformShift = _MAX_TX_DYNAMIC_RANGE - bitDepth - 3;
    var shift = _QUANT_SHIFT + transformShift + qp / 6;
    var offset = (long)deadZone << (shift - 9);
    for (var i = 0; i < 64; ++i) {
      var level = ((long)Math.Abs(coefficients[i]) * weights[i] + offset) >> shift;
      var signed = coefficients[i] < 0 ? -level : level;
      coefficients[i] = (int)Math.Clamp(signed, short.MinValue, short.MaxValue);
    }
  }
}
