using System;
using FileFormat.Core;

namespace FileFormat.Vivo;

/// <summary>
/// FFmpeg's rational arithmetic, as far as a Vivo header's frame rate needs it.
/// </summary>
/// <remarks>
/// Converted from <c>av_reduce</c> and <c>av_d2q</c> in FFmpeg's <c>libavutil/rational.c</c>
/// (Michael Niedermayer, LGPL-2.1-or-later). A header that states <c>FPS:07.94</c> and nothing else
/// has its picture duration chosen by <c>av_d2q(7.94, 10000)</c>; any other way of turning the
/// decimal into a fraction gives a different time base than the one every FFmpeg-based player uses.
/// </remarks>
internal static class VivoRational {

  /// <summary><c>av_reduce</c>: the closest fraction with both terms at most <paramref name="max"/>.</summary>
  internal static Rational Reduce(long numerator, long denominator, long max) {
    long a0Numerator = 0, a0Denominator = 1, a1Numerator = 1, a1Denominator = 0;
    var negative = numerator < 0 ^ denominator < 0;
    var divisor = _Gcd(Math.Abs(numerator), Math.Abs(denominator));
    if (divisor != 0) {
      numerator = Math.Abs(numerator) / divisor;
      denominator = Math.Abs(denominator) / divisor;
    }

    if (numerator <= max && denominator <= max) {
      a1Numerator = numerator;
      a1Denominator = denominator;
      denominator = 0;
    }

    while (denominator != 0) {
      var x = numerator / denominator;
      var nextDenominator = numerator - denominator * x;
      var a2Numerator = x * a1Numerator + a0Numerator;
      var a2Denominator = x * a1Denominator + a0Denominator;

      if (a2Numerator > max || a2Denominator > max) {
        if (a1Numerator != 0)
          x = (max - a0Numerator) / a1Numerator;
        if (a1Denominator != 0)
          x = Math.Min(x, (max - a0Denominator) / a1Denominator);

        if (denominator * (2 * x * a1Denominator + a0Denominator) > numerator * a1Denominator) {
          a1Numerator = x * a1Numerator + a0Numerator;
          a1Denominator = x * a1Denominator + a0Denominator;
        }

        break;
      }

      a0Numerator = a1Numerator;
      a0Denominator = a1Denominator;
      a1Numerator = a2Numerator;
      a1Denominator = a2Denominator;
      numerator = denominator;
      denominator = nextDenominator;
    }

    return new(negative ? -a1Numerator : a1Numerator, a1Denominator);
  }

  /// <summary><c>av_d2q</c>: the closest fraction to <paramref name="value"/> with terms at most <paramref name="max"/>.</summary>
  internal static Rational FromDouble(double value, int max) {
    if (double.IsNaN(value))
      return new(0, 0);
    if (Math.Abs(value) > int.MaxValue + 3L)
      return new(value < 0 ? -1 : 1, 0);

    // frexp's exponent less one is ILogB's; nought has none and counts as nought.
    var exponent = value == 0 ? 0 : Math.Max(Math.ILogB(value), 0);

    var denominator = 1L << (62 - exponent);
    var numerator = (long)Math.Floor(value * denominator + 0.5);
    var result = Reduce(numerator, denominator, max);
    if ((result.Numerator == 0 || result.Denominator == 0) && value != 0 && max is > 0 and < int.MaxValue)
      result = Reduce(numerator, denominator, int.MaxValue);

    return result;
  }

  private static long _Gcd(long a, long b) {
    while (b != 0)
      (a, b) = (b, a % b);
    return a;
  }
}
