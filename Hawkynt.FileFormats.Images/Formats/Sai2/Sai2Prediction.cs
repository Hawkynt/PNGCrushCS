using System;

namespace FileFormat.Sai2;

/// <summary>Guesses a value from those left of it, above it and above left, and keeps only the difference.</summary>
internal static class Sai2Prediction {

  /// <summary>Makes values of the differences of one row.</summary>
  /// <param name="differences">One for each value.</param>
  /// <param name="above">The row before, or zeros.</param>
  /// <param name="row">Where the values go.</param>
  /// <param name="full">The largest value.</param>
  /// <returns>Whether all values are within their range.</returns>
  public static bool Restore(ReadOnlySpan<short> differences, ReadOnlySpan<ushort> above, Span<ushort> row, int full) {
    var (left, aboveLeft, outside) = (0, 0, 0);
    for (var x = 0; x < row.Length; ++x) {
      var value = Math.Clamp(left + above[x] - aboveLeft, 0, full) + differences[x];
      outside |= value | full - value;
      row[x] = (ushort)value;
      (left, aboveLeft) = (value, above[x]);
    }

    return outside >= 0;
  }

  /// <summary>Makes differences of the values of one row.</summary>
  public static void Take(ReadOnlySpan<ushort> row, ReadOnlySpan<ushort> above, Span<short> differences, int full) {
    var (left, aboveLeft) = (0, 0);
    for (var x = 0; x < row.Length; ++x) {
      differences[x] = (short)(row[x] - Math.Clamp(left + above[x] - aboveLeft, 0, full));
      (left, aboveLeft) = (row[x], above[x]);
    }
  }
}
