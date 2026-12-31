using System;
using System.IO;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// The forward discrete wavelet transform for all seven VC-2 filters: the exact inverse of
/// <see cref="DiracInverseWavelet"/>.
/// </summary>
/// <remarks>
/// Written from SMPTE ST 2042-1:2022 15.4. The standard gives each filter as a list of integer lifting
/// steps for synthesis (Tables 16 to 22) and four step types with their edge rules (15.4.4.2); analysis
/// runs the same steps in reverse order with the opposite sign, which undoes each exactly whatever its
/// rounding, so at quantisation index 0 every filter is lossless. A level is analysed horizontally and
/// then vertically, the reverse of synthesis, after the low-pass band has been scaled up by the filter
/// shift (15.4.3 note 2). The levels across only, which synthesis starts with (15.4.2), come last here.
/// </remarks>
internal static class DiracForwardWavelet {

  /// <summary>One lifting step: type 1 or 2 updates even samples from odd ones, 3 or 4 odd from even.</summary>
  private readonly record struct Lift(int Type, int Offset, int[] Taps, int Shift);

  private static readonly int[] _One = [1];
  private static readonly int[] _Pair = [1, 1];
  private static readonly int[] _DeslauriersDubuc = [-1, 9, 9, -1];

  /// <summary>Synthesis steps and filter shift per wavelet index, ST 2042-1 Tables 16 to 22.</summary>
  private static readonly (Lift[] Steps, int Shift)[] _Filters = [
    ([new(2, 0, _Pair, 2), new(3, -1, _DeslauriersDubuc, 4)], 1),
    ([new(2, 0, _Pair, 2), new(3, 0, _Pair, 1)], 1),
    ([new(2, -1, _DeslauriersDubuc, 5), new(3, -1, _DeslauriersDubuc, 4)], 1),
    ([new(2, 1, _One, 1), new(3, 0, _One, 0)], 0),
    ([new(2, 1, _One, 1), new(3, 0, _One, 0)], 1),
    ([new(3, -3, [-2, 10, -25, 81, 81, -25, 10, -2], 8), new(2, -3, [-8, 21, -46, 161, 161, -46, 21, -8], 8)], 0),
    ([new(2, 0, [1817, 1817], 12), new(4, 0, [3616, 3616], 12), new(1, 0, [217, 217], 12), new(3, 0, [6497, 6497], 12)], 1),
  ];

  /// <summary>Analyses the plane in place into the subband layout <see cref="DiracCoefficientPlane"/> describes.</summary>
  internal static void Analyse(int[] buffer, int origin, int width, int height, int stride, int wavelet, int horizontalWavelet, int depth, int horizontalDepth) {
    if (wavelet is < 0 or > 6 || horizontalWavelet is < 0 or > 6)
      throw new InvalidDataException($"VC-2 wavelet indices {wavelet} and {horizontalWavelet} are not both among the seven ST 2042-1 Table 15 defines.");

    var steps = _Filters[wavelet].Steps;
    var (horizontalSteps, shift) = _Filters[horizontalWavelet];
    var line = new int[Math.Max(width, height)];
    for (var level = 0; level < depth + horizontalDepth; ++level) {
      var w = width >> level;
      var h = height >> Math.Min(level, depth);
      var rowStride = stride << Math.Min(level, depth);

      for (var y = 0; y < h; ++y) {
        var row = origin + y * rowStride;
        for (var x = 0; x < w; ++x)
          line[x] = buffer[row + x] << shift;
        _AnalyseLine(line, w, horizontalSteps);
        var half = w >> 1;
        for (var x = 0; x < half; ++x) {
          buffer[row + x] = line[2 * x];
          buffer[row + half + x] = line[2 * x + 1];
        }
      }

      if (level >= depth)
        continue;

      for (var x = 0; x < w; ++x) {
        for (var y = 0; y < h; ++y)
          line[y] = buffer[origin + y * rowStride + x];
        _AnalyseLine(line, h, steps);
        for (var y = 0; y < h; ++y)
          buffer[origin + y * rowStride + x] = line[y];
      }
    }
  }

  private static void _AnalyseLine(int[] samples, int length, Lift[] steps) {
    for (var i = steps.Length - 1; i >= 0; --i) {
      var step = steps[i];
      var inverse = step.Type switch { 1 => 2, 2 => 1, 3 => 4, _ => 3 };
      _Apply(samples, length, inverse, step.Offset, step.Taps, step.Shift);
    }
  }

  /// <summary>ST 2042-1 15.4.4.2 <c>lift1</c> to <c>lift4</c>, with their edge rules.</summary>
  private static void _Apply(int[] a, int length, int type, int offset, int[] taps, int shift) {
    var updatesEven = type <= 2;
    var adds = type is 1 or 3;
    for (var n = 0; n < length / 2; ++n) {
      long sum = 0;
      for (var i = offset; i < taps.Length + offset; ++i) {
        int position;
        if (updatesEven) {
          position = 2 * (n + i) - 1;
          position = Math.Max(Math.Min(position, length - 1), 1);
        } else {
          position = 2 * (n + i);
          position = Math.Max(Math.Min(position, length - 2), 0);
        }

        sum += (long)taps[i - offset] * a[position];
      }

      if (shift > 0)
        sum += 1L << (shift - 1);
      var delta = (int)(sum >> shift);
      var target = updatesEven ? 2 * n : 2 * n + 1;
      a[target] = adds ? a[target] + delta : a[target] - delta;
    }
  }
}
