using System;
using System.Numerics;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// A binary floating-point number with a 64-bit significand, rounded to nearest-even after every sum and
/// product: the extended precision the vendor decoder's scalar arithmetic runs in before it stores a
/// result as single precision.
/// </summary>
/// <remarks>
/// Neither <see cref="float"/> nor <see cref="double"/> can stand in for it. A sum of two single-precision
/// products is rounded once at 64 bits and again on the store, and a double rounds it at 53 bits instead,
/// which lands on the other side of a single-precision tie often enough to change decoded pixels. Only
/// finite values are represented; the callers refuse coefficients large enough to overflow.
/// </remarks>
internal readonly struct Pvw2Extended {

  private const int _SIGNIFICAND_BITS = 64;

  /// <summary>The significand, its top bit set unless the value is zero.</summary>
  private readonly ulong _significand;

  /// <summary>The power of two the significand, read as an integer, is scaled by.</summary>
  private readonly int _exponent;

  private readonly bool _negative;

  private Pvw2Extended(ulong significand, int exponent, bool negative) {
    this._significand = significand;
    this._exponent = exponent;
    this._negative = negative;
  }

  private bool _IsZero => this._significand == 0;

  public static Pvw2Extended FromSingle(float value) {
    if (!float.IsFinite(value))
      throw new ArgumentOutOfRangeException(nameof(value), "Only finite values are represented.");

    var bits = BitConverter.SingleToUInt32Bits(value);
    var negative = (bits & 0x80000000) != 0;
    var field = (int)(bits >> 23 & 0xFF);
    ulong significand = bits & 0x7FFFFF;
    int exponent;
    if (field == 0)
      exponent = -149;
    else {
      significand |= 0x800000;
      exponent = field - 150;
    }

    if (significand == 0)
      return new(0, 0, negative);

    var shift = BitOperations.LeadingZeroCount(significand);
    return new(significand << shift, exponent - shift, negative);
  }

  public static implicit operator Pvw2Extended(float value) => FromSingle(value);

  public static Pvw2Extended operator +(Pvw2Extended a, Pvw2Extended b) {
    if (b._IsZero)
      return a._IsZero ? new(0, 0, a._negative && b._negative) : a;
    if (a._IsZero)
      return b;

    // Order by magnitude so the difference, when the signs differ, is never negative.
    if (a._exponent < b._exponent || a._exponent == b._exponent && a._significand < b._significand)
      (a, b) = (b, a);

    // 63 guard bits below each significand, with everything shifted out of the smaller one folded into
    // a sticky bit, decide the rounding exactly.
    var larger = (UInt128)a._significand << 63;
    var smaller = (UInt128)b._significand << 63;
    var distance = a._exponent - b._exponent;
    if (distance >= 127)
      smaller = 1;
    else if (distance > 0) {
      var lost = (smaller & ((UInt128.One << distance) - 1)) != 0;
      smaller >>= distance;
      if (lost)
        smaller |= 1;
    }

    var sum = a._negative == b._negative ? larger + smaller : larger - smaller;
    return sum == 0 ? new(0, 0, false) : _Round(sum, a._exponent - 63, a._negative);
  }

  public static Pvw2Extended operator -(Pvw2Extended a, Pvw2Extended b)
    => a + new Pvw2Extended(b._significand, b._exponent, !b._negative);

  public static Pvw2Extended operator *(Pvw2Extended a, Pvw2Extended b) {
    var negative = a._negative != b._negative;
    if (a._IsZero || b._IsZero)
      return new(0, 0, negative);

    return _Round((UInt128)a._significand * b._significand, a._exponent + b._exponent, negative);
  }

  /// <summary>Rounds to the nearest single-precision value, ties to even, as a store to a float does.</summary>
  public float ToSingle() {
    if (this._IsZero)
      return this._negative ? -0f : 0f;

    // The value lies in [2^top, 2^(top+1)).
    var top = this._exponent + _SIGNIFICAND_BITS - 1;
    var dropped = 40 + Math.Max(0, -126 - top);
    if (dropped > 127)
      return this._negative ? -0f : 0f;

    UInt128 whole = this._significand;
    var kept = whole >> dropped;
    var rest = whole & ((UInt128.One << dropped) - 1);
    var half = UInt128.One << (dropped - 1);
    if (rest > half || rest == half && (kept & 1) != 0)
      ++kept;

    uint bits;
    if (top < -126)
      bits = (uint)kept; // subnormal; a carry into bit 23 is exactly the smallest normal value
    else {
      if (kept >> 24 != 0) {
        kept >>= 1;
        ++top;
      }

      var field = top + 127;
      bits = field >= 0xFF ? 0x7F800000u : (uint)field << 23 | (uint)kept & 0x7FFFFF;
    }

    if (this._negative)
      bits |= 0x80000000;
    return BitConverter.UInt32BitsToSingle(bits);
  }

  /// <summary>Rounds a wide significand, scaled by 2^<paramref name="exponent"/>, to 64 bits, ties to even.</summary>
  private static Pvw2Extended _Round(UInt128 value, int exponent, bool negative) {
    var shift = (int)UInt128.LeadingZeroCount(value);
    value <<= shift;
    exponent -= shift;
    var significand = (ulong)(value >> 64);
    var rest = (ulong)value;
    exponent += 64;
    const ulong half = 1UL << 63;
    if (rest > half || rest == half && (significand & 1) != 0) {
      ++significand;
      if (significand == 0) {
        significand = half;
        ++exponent;
      }
    }

    return new(significand, exponent, negative);
  }
}
