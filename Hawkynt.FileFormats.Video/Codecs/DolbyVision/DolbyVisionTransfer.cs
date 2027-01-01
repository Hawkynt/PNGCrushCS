using System;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>
/// The perceptual quantiser of SMPTE ST 2084 in both directions, by interpolation in tables. The error stays below a
/// quarter of a 16-bit step.
/// </summary>
internal static class DolbyVisionTransfer {

  private const double _M1 = 2610 / 16384d;
  private const double _M2 = 2523 / 4096d * 128;
  private const double _C1 = 3424 / 4096d;
  private const double _C2 = 2413 / 4096d * 32;
  private const double _C3 = 2392 / 4096d * 32;

  private const int _STEPS = 1 << 14;

  /// <summary>Mantissa bits that choose an entry of the table from light to code; the others interpolate.</summary>
  private const int _MANTISSA_BITS = 8;

  private const int _SHIFT = 23 - _MANTISSA_BITS;

  /// <summary>The bits of 2^-48, below which light is as good as none.</summary>
  private const int _DARKEST = (127 - 48) << 23;

  private static readonly float[] _ToLight = _Build(_STEPS + 2, static i => _Light(i / (double)_STEPS));

  private static readonly float[] _ToCode = _Build(
    (48 << _MANTISSA_BITS) + 2, static i => _Code(BitConverter.Int32BitsToSingle(_DARKEST + (i << _SHIFT))));

  /// <summary>From a code to light, both from 0 to 1. Codes outside are clamped.</summary>
  internal static float ToLight(float code) {
    var at = Math.Clamp(code, 0f, 1f) * _STEPS;
    var index = (int)at;
    var low = _ToLight[index];
    return low + (_ToLight[index + 1] - low) * (at - index);
  }

  /// <summary>From light to a code, both from 0 to 1. Light outside is clamped.</summary>
  internal static float ToCode(float light) {
    var bits = BitConverter.SingleToInt32Bits(Math.Min(light, 1f)) - _DARKEST;
    if (bits < 0 || !(light > 0))
      return 0;

    var index = bits >> _SHIFT;
    var low = _ToCode[index];
    return low + (_ToCode[index + 1] - low) * ((bits & ((1 << _SHIFT) - 1)) * (1f / (1 << _SHIFT)));
  }

  private static double _Light(double code) {
    var power = Math.Pow(Math.Min(code, 1), 1 / _M2);
    return Math.Pow(Math.Max(power - _C1, 0) / (_C2 - _C3 * power), 1 / _M1);
  }

  private static double _Code(double light) {
    var power = Math.Pow(Math.Min(light, 1), _M1);
    return Math.Pow((_C1 + _C2 * power) / (1 + _C3 * power), _M2);
  }

  private static float[] _Build(int length, Func<int, double> value) {
    var table = new float[length];
    for (var i = 0; i < length; ++i)
      table[i] = (float)value(i);
    return table;
  }
}
