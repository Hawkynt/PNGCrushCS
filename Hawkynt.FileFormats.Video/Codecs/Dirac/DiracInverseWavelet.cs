using System;
using System.IO;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// The inverse discrete wavelet transform of Dirac and VC-2, for all seven filters of ST 2042-1 Table 15.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/dirac_dwt.c</c>, <c>dirac_dwt.h</c> and
/// <c>dirac_dwt_template.c</c> (David Conrad, Jordi Ortiz; LGPL-2.1-or-later; see
/// THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt). The lifting steps and their rounding, the edge extension and
/// the per-level filter shift are FFmpeg's exactly. FFmpeg runs the vertical lifting as a pipeline a
/// few rows at a time, interleaved across levels; this runs every lifting step over a whole level
/// before the next, which reads the same rows in the same state and so produces the same samples.
/// <para/>
/// In two places the standard is followed and not FFmpeg: the last shift of the Daubechies filter rounds to
/// the nearest (15.4.3 step 4), and the (13,7) filter repeats the outermost high-pass sample of a row of fewer
/// than three (15.4.4.2). The BBC reference decoder and the Schroedinger decoder do so as well.
/// <para/>
/// The coefficients live where FFmpeg keeps them: one buffer per plane, the subbands of a level
/// interleaved by rows (low-pass on even rows, high-pass on odd) and side by side across, so a level
/// reconstructs in place into the low-pass quadrant of the next finer one.
/// </remarks>
internal static class DiracInverseWavelet {

  internal const int DeslauriersDubuc97 = 0;
  internal const int LeGall53 = 1;
  internal const int DeslauriersDubuc137 = 2;
  internal const int HaarNoShift = 3;
  internal const int HaarSingleShift = 4;
  internal const int Fidelity = 5;
  internal const int Daubechies97 = 6;

  /// <summary>
  /// Inverse transforms a plane of <paramref name="width"/> by <paramref name="height"/> coefficients: first the
  /// levels that double the width alone (15.4.2), then those that double both (15.4.3).
  /// </summary>
  /// <param name="buffer">The coefficient buffer; <paramref name="origin"/> is the first coefficient and at least one element precedes it.</param>
  /// <param name="origin">Where the first coefficient is.</param>
  /// <param name="width">The padded width, a multiple of 2^(<paramref name="depth"/> + <paramref name="horizontalDepth"/>).</param>
  /// <param name="height">The padded height, a multiple of 2^<paramref name="depth"/>.</param>
  /// <param name="stride">Elements from one row to the next.</param>
  /// <param name="wavelet">The ST 2042-1 Table 15 index of the filter that runs down the columns.</param>
  /// <param name="horizontalWavelet">The index of the filter that runs along the rows; the shift after a level is this one's.</param>
  /// <param name="depth">The number of transform levels both ways.</param>
  /// <param name="horizontalDepth">The number of further, coarser levels across only.</param>
  /// <param name="temp">Scratch of at least <paramref name="width"/> + 16 elements.</param>
  internal static void Synthesise(int[] buffer, int origin, int width, int height, int stride, int wavelet, int horizontalWavelet, int depth, int horizontalDepth, int[] temp) {
    for (var level = depth + horizontalDepth - 1; level >= depth; --level)
      for (var row = 0; row < height >> depth; ++row)
        _Horizontal(buffer, origin + row * (stride << depth), width >> level, temp, horizontalWavelet);

    for (var level = depth - 1; level >= 0; --level) {
      var levelWidth = width >> level;
      var levelHeight = height >> level;
      var levelStride = stride << level;

      _Vertical(buffer, origin, levelWidth, levelHeight, levelStride, wavelet);
      for (var row = 0; row < levelHeight; ++row)
        _Horizontal(buffer, origin + row * levelStride, levelWidth, temp, horizontalWavelet);
    }
  }

  private static int _Clip(int value, int low, int high) => value < low ? low : value > high ? high : value;

  /// <summary>FFmpeg's <c>avpriv_mirror</c>: reflects about the first and the last index.</summary>
  private static int _Mirror(int value, int last) => value < 0 ? -value : value > last ? 2 * last - value : value;

  private static void _Vertical(int[] b, int origin, int width, int height, int stride, int wavelet) {
    switch (wavelet) {
      case DeslauriersDubuc97:
        for (var r = 0; r < height; r += 2) {
          int up = origin + _Clip(r - 1, 1, height - 1) * stride, down = origin + _Clip(r + 1, 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (b[up + x] + b[down + x] + 2) >> 2;
        }
        _DeslauriersDubucHighVertical(b, origin, width, height, stride);
        break;

      case LeGall53:
        for (var r = 0; r < height; r += 2) {
          int up = origin + _Mirror(r - 1, height - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (b[up + x] + b[down + x] + 2) >> 2;
        }
        for (var r = 1; r < height; r += 2) {
          int up = origin + (r - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] += (b[up + x] + b[down + x] + 1) >> 1;
        }
        break;

      case DeslauriersDubuc137:
        for (var r = 0; r < height; r += 2) {
          int m3 = origin + _Clip(r - 3, 1, height - 1) * stride, m1 = origin + _Clip(r - 1, 1, height - 1) * stride;
          int p1 = origin + _Clip(r + 1, 1, height - 1) * stride, p3 = origin + _Clip(r + 3, 1, height - 1) * stride;
          var at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (9 * b[m1 + x] + 9 * b[p1 + x] - b[p3 + x] - b[m3 + x] + 16) >> 5;
        }
        _DeslauriersDubucHighVertical(b, origin, width, height, stride);
        break;

      case HaarNoShift:
      case HaarSingleShift:
        for (var r = 1; r < height; r += 2) {
          int low = origin + (r - 1) * stride, high = origin + r * stride;
          for (var x = 0; x < width; ++x) {
            b[low + x] -= (b[high + x] + 1) >> 1;
            b[high + x] += b[low + x];
          }
        }
        break;

      case Fidelity: {
        Span<int> rows = stackalloc int[8];
        for (var r = 1; r < height; r += 2) {
          for (var i = 0; i < 8; ++i)
            rows[i] = origin + _Clip(r - 7 + 2 * i, 0, height - 2) * stride;
          var at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] += (-2 * (b[rows[0] + x] + b[rows[7] + x]) + 10 * (b[rows[1] + x] + b[rows[6] + x])
                          - 25 * (b[rows[2] + x] + b[rows[5] + x]) + 81 * (b[rows[3] + x] + b[rows[4] + x]) + 128) >> 8;
        }
        for (var r = 0; r < height; r += 2) {
          for (var i = 0; i < 8; ++i)
            rows[i] = origin + _Clip(r - 7 + 2 * i, 1, height - 1) * stride;
          var at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (-8 * (b[rows[0] + x] + b[rows[7] + x]) + 21 * (b[rows[1] + x] + b[rows[6] + x])
                          - 46 * (b[rows[2] + x] + b[rows[5] + x]) + 161 * (b[rows[3] + x] + b[rows[4] + x]) + 128) >> 8;
        }
        break;
      }

      case Daubechies97:
        for (var r = 0; r < height; r += 2) {
          int up = origin + _Mirror(r - 1, height - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (1817 * (b[up + x] + b[down + x]) + 2048) >> 12;
        }
        for (var r = 1; r < height; r += 2) {
          int up = origin + (r - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] -= (113 * (b[up + x] + b[down + x]) + 64) >> 7;
        }
        for (var r = 0; r < height; r += 2) {
          int up = origin + _Mirror(r - 1, height - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] += (217 * (b[up + x] + b[down + x]) + 2048) >> 12;
        }
        for (var r = 1; r < height; r += 2) {
          int up = origin + (r - 1) * stride, down = origin + _Mirror(r + 1, height - 1) * stride, at = origin + r * stride;
          for (var x = 0; x < width; ++x)
            b[at + x] += (6497 * (b[up + x] + b[down + x]) + 2048) >> 12;
        }
        break;

      default:
        throw new InvalidDataException($"Dirac/VC-2 wavelet index {wavelet} is not one of the seven ST 2042-1 Table 15 defines.");
    }
  }

  /// <summary>The high-pass step both Deslauriers-Dubuc filters share: four even neighbours, rounded by 16.</summary>
  private static void _DeslauriersDubucHighVertical(int[] b, int origin, int width, int height, int stride) {
    for (var r = 1; r < height; r += 2) {
      int m3 = origin + _Clip(r - 3, 0, height - 2) * stride, m1 = origin + _Clip(r - 1, 0, height - 2) * stride;
      int p1 = origin + _Clip(r + 1, 0, height - 2) * stride, p3 = origin + _Clip(r + 3, 0, height - 2) * stride;
      var at = origin + r * stride;
      for (var x = 0; x < width; ++x)
        b[at + x] += (9 * b[m1 + x] + 9 * b[p1 + x] - b[p3 + x] - b[m3 + x] + 8) >> 4;
    }
  }

  private static void _Horizontal(int[] b, int row, int w, int[] temp, int wavelet) {
    var w2 = w >> 1;
    const int t = 8; // temp[t - 1] stands for FFmpeg's tmp[-1]

    switch (wavelet) {
      case LeGall53:
        temp[t] = b[row] - ((b[row + w2] + b[row + w2] + 2) >> 2);
        for (var x = 1; x < w2; ++x) {
          temp[t + x] = b[row + x] - ((b[row + x + w2 - 1] + b[row + x + w2] + 2) >> 2);
          temp[t + x + w2 - 1] = b[row + x + w2 - 1] + ((temp[t + x - 1] + temp[t + x] + 1) >> 1);
        }
        temp[t + w - 1] = b[row + w - 1] + ((temp[t + w2 - 1] + temp[t + w2 - 1] + 1) >> 1);
        _Interleave(b, row, temp, t, t + w2, w2, 1, 1);
        break;

      case DeslauriersDubuc97:
        temp[t] = b[row] - ((b[row + w2] + b[row + w2] + 2) >> 2);
        for (var x = 1; x < w2; ++x)
          temp[t + x] = b[row + x] - ((b[row + x + w2 - 1] + b[row + x + w2] + 2) >> 2);
        _DeslauriersDubucHighHorizontal(b, row, temp, t, w2);
        break;

      case DeslauriersDubuc137:
        for (var x = 0; x < w2; ++x)
          temp[t + x] = _Dd137Low(
            b[row + w2 + Math.Max(x - 2, 0)], b[row + w2 + Math.Max(x - 1, 0)], b[row + x], b[row + w2 + x], b[row + w2 + Math.Min(x + 1, w2 - 1)]);
        _DeslauriersDubucHighHorizontal(b, row, temp, t, w2);
        break;

      case HaarNoShift:
      case HaarSingleShift: {
        var shift = wavelet == HaarSingleShift ? 1 : 0;
        for (var x = 0; x < w2; ++x) {
          temp[t + x] = b[row + x] - ((b[row + x + w2] + 1) >> 1);
          temp[t + x + w2] = b[row + x + w2] + temp[t + x];
        }
        _Interleave(b, row, temp, t, t + w2, w2, shift, shift);
        break;
      }

      case Fidelity: {
        Span<int> v = stackalloc int[8];
        for (var x = 0; x < w2; ++x) {
          for (var i = 0; i < 8; ++i)
            v[i] = b[row + _Clip(x - 3 + i, 0, w2 - 1)];
          temp[t + x] = b[row + x + w2]
                        + ((-2 * (v[0] + v[7]) + 10 * (v[1] + v[6]) - 25 * (v[2] + v[5]) + 81 * (v[3] + v[4]) + 128) >> 8);
        }
        for (var x = 0; x < w2; ++x) {
          for (var i = 0; i < 8; ++i)
            v[i] = temp[t + _Clip(x - 4 + i, 0, w2 - 1)];
          temp[t + x + w2] = b[row + x]
                             - ((-8 * (v[0] + v[7]) + 21 * (v[1] + v[6]) - 46 * (v[2] + v[5]) + 161 * (v[3] + v[4]) + 128) >> 8);
        }
        _Interleave(b, row, temp, t + w2, t, w2, 0, 0);
        break;
      }

      case Daubechies97: {
        temp[t] = b[row] - ((1817 * (b[row + w2] + b[row + w2]) + 2048) >> 12);
        for (var x = 1; x < w2; ++x) {
          temp[t + x] = b[row + x] - ((1817 * (b[row + x + w2 - 1] + b[row + x + w2]) + 2048) >> 12);
          temp[t + x + w2 - 1] = b[row + x + w2 - 1] - ((113 * (temp[t + x - 1] + temp[t + x]) + 64) >> 7);
        }
        temp[t + w - 1] = b[row + w - 1] - ((113 * (temp[t + w2 - 1] + temp[t + w2 - 1]) + 64) >> 7);

        var b0 = temp[t] + ((217 * (temp[t + w2] + temp[t + w2]) + 2048) >> 12);
        var b2 = b0;
        b[row] = (b0 + 1) >> 1;
        for (var x = 1; x < w2; ++x) {
          b2 = temp[t + x] + ((217 * (temp[t + x + w2 - 1] + temp[t + x + w2]) + 2048) >> 12);
          var b1 = temp[t + x + w2 - 1] + ((6497 * (b0 + b2) + 2048) >> 12);
          b[row + 2 * x - 1] = (b1 + 1) >> 1;
          b[row + 2 * x] = (b2 + 1) >> 1;
          b0 = b2;
        }
        b[row + w - 1] = (temp[t + w - 1] + ((6497 * (b2 + b2) + 2048) >> 12) + 1) >> 1;
        break;
      }

      default:
        throw new InvalidDataException($"Dirac/VC-2 wavelet index {wavelet} is not one of the seven ST 2042-1 Table 15 defines.");
    }
  }

  private static int _Dd137Low(int b0, int b1, int b2, int b3, int b4) => b2 - ((9 * b1 + 9 * b3 - b4 - b0 + 16) >> 5);

  /// <summary>The odd (high-pass) half of both Deslauriers-Dubuc filters, with the edges extended and the filter shift.</summary>
  private static void _DeslauriersDubucHighHorizontal(int[] b, int row, int[] temp, int t, int w2) {
    temp[t - 1] = temp[t];
    temp[t + w2 + 1] = temp[t + w2] = temp[t + w2 - 1];

    for (var x = 0; x < w2; ++x) {
      var high = b[row + x + w2] + ((9 * temp[t + x] + 9 * temp[t + x + 1] - temp[t + x + 2] - temp[t + x - 1] + 8) >> 4);
      b[row + 2 * x] = (temp[t + x] + 1) >> 1;
      b[row + 2 * x + 1] = (high + 1) >> 1;
    }
  }

  private static void _Interleave(int[] b, int row, int[] temp, int even, int odd, int w2, int add, int shift) {
    for (var i = 0; i < w2; ++i) {
      b[row + 2 * i] = (temp[even + i] + add) >> shift;
      b[row + 2 * i + 1] = (temp[odd + i] + add) >> shift;
    }
  }
}
