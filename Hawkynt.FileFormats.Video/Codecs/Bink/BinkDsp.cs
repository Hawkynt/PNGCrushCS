using System;

namespace FileFormat.Codecs.Bink;

/// <summary>
/// Bink's integer 8x8 inverse DCT and the three block helpers around it, converted from FFmpeg's
/// <c>libavcodec/binkdsp.c</c> (Konstantin Shishkov, LGPL-2.1-or-later; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>).
/// </summary>
/// <remarks>
/// The arithmetic is kept exactly as FFmpeg does it, because it is what every Bink file was measured
/// against: products wrap at 32 bits before the arithmetic shift by eleven, the column pass is skipped
/// for a column whose AC terms are all zero, the row pass rounds with <c>+ 0x7F &gt;&gt; 8</c>, and
/// results are stored into bytes by truncation rather than clamping — Bink's encoder never produces
/// out-of-range samples, and a decoder that clamped would disagree with FFmpeg on a stream that did.
/// </remarks>
internal static class BinkDsp {

  private const int _A1 = 2896;
  private const int _A2 = 2217;
  private const int _A3 = 3784;
  private const int _A4 = -5352;

  private static int _Mul(int x, int y) => unchecked(x * y) >> 11;

  /// <summary>One 1-D pass over eight values <paramref name="step"/> apart, results stored
  /// <paramref name="outStep"/> apart; <paramref name="round"/> applies the row pass's rounding.</summary>
  private static void _Transform(ReadOnlySpan<int> source, int step, Span<int> destination, int outStep, bool round) {
    var a0 = source[0] + source[4 * step];
    var a1 = source[0] - source[4 * step];
    var a2 = source[2 * step] + source[6 * step];
    var a3 = _Mul(_A1, source[2 * step] - source[6 * step]);
    var a4 = source[5 * step] + source[3 * step];
    var a5 = source[5 * step] - source[3 * step];
    var a6 = source[step] + source[7 * step];
    var a7 = source[step] - source[7 * step];
    var b0 = a4 + a6;
    var b1 = _Mul(_A3, a5 + a7);
    var b2 = _Mul(_A4, a5) - b0 + b1;
    var b3 = _Mul(_A1, a6 - a4) - b2;
    var b4 = _Mul(_A2, a7) + b3 - b1;

    destination[0] = _Munge(a0 + a2 + b0, round);
    destination[outStep] = _Munge(a1 + a3 - a2 + b2, round);
    destination[2 * outStep] = _Munge(a1 - a3 + a2 + b3, round);
    destination[3 * outStep] = _Munge(a0 - a2 - b4, round);
    destination[4 * outStep] = _Munge(a0 - a2 + b4, round);
    destination[5 * outStep] = _Munge(a1 - a3 + a2 - b3, round);
    destination[6 * outStep] = _Munge(a1 + a3 - a2 - b2, round);
    destination[7 * outStep] = _Munge(a0 + a2 - b0, round);
  }

  private static int _Munge(int value, bool round) => round ? (value + 0x7F) >> 8 : value;

  private static void _Columns(ReadOnlySpan<int> block, Span<int> temp) {
    for (var i = 0; i < 8; ++i) {
      var column = block[i..];
      if ((column[8] | column[16] | column[24] | column[32] | column[40] | column[48] | column[56]) == 0) {
        for (var r = 0; r < 8; ++r)
          temp[i + r * 8] = column[0];
        continue;
      }

      _Transform(column, 8, temp[i..], 8, round: false);
    }
  }

  /// <summary>Transforms <paramref name="block"/> in place (coefficients in, residual out).</summary>
  internal static void Idct(Span<int> block) {
    Span<int> temp = stackalloc int[64];
    _Columns(block, temp);
    for (var i = 0; i < 8; ++i)
      _Transform(temp[(8 * i)..], 1, block[(8 * i)..], 1, round: true);
  }

  /// <summary>Transforms <paramref name="block"/> and stores the result as pixels.</summary>
  internal static void IdctPut(byte[] destination, int at, int stride, Span<int> block) {
    Span<int> temp = stackalloc int[64];
    Span<int> row = stackalloc int[8];
    _Columns(block, temp);
    for (var i = 0; i < 8; ++i) {
      _Transform(temp[(8 * i)..], 1, row, 1, round: true);
      var line = at + i * stride;
      for (var j = 0; j < 8; ++j)
        destination[line + j] = unchecked((byte)row[j]);
    }
  }

  /// <summary>Transforms <paramref name="block"/> and adds the result to the pixels.</summary>
  internal static void IdctAdd(byte[] destination, int at, int stride, Span<int> block) {
    Idct(block);
    for (var i = 0; i < 8; ++i) {
      var line = at + i * stride;
      for (var j = 0; j < 8; ++j)
        destination[line + j] = unchecked((byte)(destination[line + j] + block[i * 8 + j]));
    }
  }

  /// <summary>Paints an 8x8 block as a 16x16 one, every sample doubled both ways.</summary>
  internal static void ScaleBlock(ReadOnlySpan<byte> source, byte[] destination, int at, int stride) {
    for (var j = 0; j < 8; ++j) {
      var top = at + 2 * j * stride;
      var bottom = top + stride;
      for (var i = 0; i < 8; ++i) {
        var value = source[j * 8 + i];
        destination[top + 2 * i] = value;
        destination[top + 2 * i + 1] = value;
        destination[bottom + 2 * i] = value;
        destination[bottom + 2 * i + 1] = value;
      }
    }
  }

  /// <summary>Adds a residual to an 8x8 block of pixels, wrapping as bytes do.</summary>
  internal static void AddPixels(byte[] destination, int at, int stride, ReadOnlySpan<short> block) {
    for (var i = 0; i < 8; ++i) {
      var line = at + i * stride;
      for (var j = 0; j < 8; ++j)
        destination[line + j] = unchecked((byte)(destination[line + j] + block[i * 8 + j]));
    }
  }
}
