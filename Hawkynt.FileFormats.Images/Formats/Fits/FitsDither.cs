using System;

namespace FileFormat.Fits;

/// <summary>The fixed pseudo-random sequence of the subtractive dithering in FITS tile compression.</summary>
/// <remarks>
/// The convention fixes the sequence so that every reader can undo the dither a writer applied: the
/// Park-Miller minimal standard generator (multiplier 16807, modulus 2^31 - 1, seed 1), 10000
/// values kept as single-precision floats. The 10000th seed must be 1043618065; CFITSIO checks
/// this, and so does the static constructor here. Converted from CFITSIO's
/// <c>fits_init_randoms</c> (NASA licence, see THIRD-PARTY-NOTICE.Cfitsio.txt).
/// </remarks>
internal static class FitsDither {

  /// <summary>Length of the sequence (CFITSIO's <c>N_RANDOM</c>).</summary>
  internal const int Count = 10000;

  private static readonly float[] _values = _Generate();

  internal static ReadOnlySpan<float> Values => _values;

  private static float[] _Generate() {
    const double a = 16807.0;
    const double m = 2147483647.0;
    var values = new float[Count];
    var seed = 1.0;
    for (var i = 0; i < Count; ++i) {
      var temp = a * seed;
      seed = temp - m * (int)(temp / m);
      values[i] = (float)(seed / m);
    }

    if ((int)seed != 1043618065)
      throw new InvalidOperationException("The FITS dither sequence came out wrong.");
    return values;
  }

  /// <summary>Walks the sequence the way the dithering of one tile does.</summary>
  /// <param name="tileSeed">The one-based tile row plus ZDITHER0 minus one, as CFITSIO counts.</param>
  internal ref struct Cursor {
    private int _seed;
    private int _next;

    internal Cursor(long tileSeed) {
      this._seed = (int)((tileSeed - 1) % Count);
      this._next = (int)(_values[this._seed] * 500);
    }

    /// <summary>The current value; then moves on.</summary>
    internal float Next() {
      var value = _values[this._next];
      this.Skip();
      return value;
    }

    /// <summary>Moves on without using the value, as a null pixel does.</summary>
    internal void Skip() {
      if (++this._next != Count)
        return;
      if (++this._seed == Count)
        this._seed = 0;
      this._next = (int)(_values[this._seed] * 500);
    }
  }
}
