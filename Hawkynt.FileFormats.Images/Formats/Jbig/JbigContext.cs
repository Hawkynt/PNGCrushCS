namespace FileFormat.Jbig;

/// <summary>The context templates of the lowest resolution layer, ITU-T T.82 clause 6.5.2 (Figures 9 and 10).</summary>
/// <remarks>
/// <para>
/// Every pixel is coded in one of 1024 contexts formed from ten neighbours already known to both
/// sides. The order of the bits matters beyond naming the contexts consistently: the pseudo-pixel of
/// typical prediction is coded in a context that is also an ordinary pixel context, and it is
/// specified as a pattern of template pixels, so a different bit order would make it share the
/// statistics of a different neighbourhood than every other decoder.
/// </para>
/// <para>
/// One template pixel, the adaptive one (AT), may be moved by an <c>ATMOVE</c> marker segment to
/// <c>(x - tx, y - ty)</c>. The header fields MX and MY only bound how far it may go; until a
/// stripe moves it, it sits at its default place, which in both templates is <c>(x + 2, y - 1)</c>.
/// </para>
/// <para>
/// The functions work on unpacked lines, one byte (0 or 1) per pixel, that start
/// <see cref="Margin"/> zero bytes before pixel 0 and end as many after the last, so that every
/// neighbour outside the picture reads as 0 without a bounds test.
/// </para>
/// </remarks>
internal static class JbigContext {

  /// <summary>Contexts a ten-pixel template addresses.</summary>
  internal const int ContextCount = 1024;

  /// <summary>Zero pixels kept on each side of an unpacked line: room for the farthest adaptive pixel (MX is at most 127) plus the fixed template.</summary>
  internal const int Margin = 136;

  /// <summary>The context the three-line template codes the typical-prediction pseudo-pixel SLNTP in.</summary>
  internal const int TypicalPredictionThreeLine = 0x0E5;

  /// <summary>The context the two-line template codes the typical-prediction pseudo-pixel SLNTP in.</summary>
  internal const int TypicalPredictionTwoLine = 0x195;

  /// <summary>The three-line template's pixels as (dx, dy), from context bit 9 down to bit 0; the entry at bit 2 is the adaptive pixel in its default place.</summary>
  internal static readonly (int dx, int dy)[] ThreeLinePositions = [
    (-1, -2), (0, -2), (1, -2),
    (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1),
    (-2, 0), (-1, 0),
  ];

  /// <summary>The two-line template's pixels as (dx, dy), from context bit 9 down to bit 0; the entry at bit 4 is the adaptive pixel in its default place.</summary>
  internal static readonly (int dx, int dy)[] TwoLinePositions = [
    (-3, -1), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1),
    (-4, 0), (-3, 0), (-2, 0), (-1, 0),
  ];

  /// <summary>The three-line context of the pixel at <paramref name="o"/>, with <paramref name="at"/> standing in for the adaptive pixel.</summary>
  /// <param name="above2">Line y - 2, unpacked with margins.</param>
  /// <param name="above1">Line y - 1, unpacked with margins.</param>
  /// <param name="current">Line y, unpacked with margins, filled up to the pixel being coded.</param>
  /// <param name="o">Index of the pixel being coded: its x plus <see cref="Margin"/>.</param>
  /// <param name="at">Value of the adaptive pixel, 0 or 1.</param>
  internal static int ThreeLine(byte[] above2, byte[] above1, byte[] current, int o, int at)
    => above2[o - 1] << 9 | above2[o] << 8 | above2[o + 1] << 7
       | above1[o - 2] << 6 | above1[o - 1] << 5 | above1[o] << 4 | above1[o + 1] << 3 | at << 2
       | current[o - 2] << 1 | current[o - 1];

  /// <summary>The two-line context of the pixel at <paramref name="o"/>, with <paramref name="at"/> standing in for the adaptive pixel.</summary>
  /// <param name="above1">Line y - 1, unpacked with margins.</param>
  /// <param name="current">Line y, unpacked with margins, filled up to the pixel being coded.</param>
  /// <param name="o">Index of the pixel being coded: its x plus <see cref="Margin"/>.</param>
  /// <param name="at">Value of the adaptive pixel, 0 or 1.</param>
  internal static int TwoLine(byte[] above1, byte[] current, int o, int at)
    => above1[o - 3] << 9 | above1[o - 2] << 8 | above1[o - 1] << 7 | above1[o] << 6 | above1[o + 1] << 5 | at << 4
       | current[o - 4] << 3 | current[o - 3] << 2 | current[o - 2] << 1 | current[o - 1];

  /// <summary>The three-line context with the adaptive pixel in its default place, for lines without margins.</summary>
  /// <param name="cur">Line y, one byte per pixel; pixels from x on are not consulted.</param>
  /// <param name="prev1">Line y - 1.</param>
  /// <param name="prev2">Line y - 2.</param>
  /// <param name="x">The pixel's column.</param>
  /// <param name="width">The line's length; columns outside it read as 0.</param>
  internal static int GetContext(byte[] cur, byte[] prev1, byte[] prev2, int x, int width) {
    var cx = 0;
    foreach (var (dx, dy) in ThreeLinePositions) {
      var px = x + dx;
      var line = dy switch { 0 => cur, -1 => prev1, _ => prev2 };
      cx = cx << 1 | (px >= 0 && px < width ? line[px] & 1 : 0);
    }

    return cx;
  }
}
