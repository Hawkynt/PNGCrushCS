namespace FileFormat.Codecs.DolbyVision;

/// <summary>One piece of a reshaping curve: a polynomial of the component itself, or a regression over all three.</summary>
/// <param name="Polynomial">The factors of x^0, x^1 and x^2; null for a regression.</param>
/// <param name="Constant">The constant of a regression.</param>
/// <param name="Regression">
/// Seven factors for each order of a regression: of the three components, then of their products 1·2, 1·3, 2·3 and 1·2·3.
/// </param>
internal sealed record DolbyVisionPiece(double[]? Polynomial, double Constant, double[][] Regression);

/// <summary>The curve that turns a component of the base layer into the composed signal.</summary>
/// <param name="Pivots">Where the pieces begin, and where the last one ends, in codes of the base layer.</param>
/// <param name="Pieces">One piece for each pair of neighbouring pivots.</param>
internal sealed record DolbyVisionCurve(int[] Pivots, DolbyVisionPiece[] Pieces);

/// <summary>How a component of the enhancement layer turns into a residual.</summary>
/// <param name="Offset">The code that stands for no residual.</param>
/// <param name="Maximum">The largest residual either way.</param>
/// <param name="Slope">The residual one code is worth.</param>
/// <param name="Threshold">The residual added beyond the dead zone.</param>
internal sealed record DolbyVisionResidual(int Offset, double Maximum, double Slope, double Threshold) {

  /// <summary>Whether the residual is zero for every code the layer is allowed to hold.</summary>
  internal bool IsZero => this is { Offset: 0, Maximum: 1, Slope: 0, Threshold: 0 };
}

/// <summary>The reshaping of one picture.</summary>
/// <param name="Curves">One curve for each component.</param>
/// <param name="Residuals">One rule for each component, or null where the stream has no residual.</param>
internal sealed record DolbyVisionMapping(DolbyVisionCurve[] Curves, DolbyVisionResidual[]? Residuals) {

  /// <summary>Whether the enhancement layer changes the picture (a full layer, FEL) or is empty (a minimal one, MEL).</summary>
  internal bool NeedsEnhancementLayer => this.Residuals is { } residuals && !System.Array.TrueForAll(residuals, static r => r.IsZero);
}

/// <summary>How the composed signal turns into light.</summary>
/// <param name="ToNonlinear">The matrix from the signal to the PQ-coded cone responses, row by row.</param>
/// <param name="Offsets">What is taken off the signal first.</param>
/// <param name="ToCone">The matrix applied to the linear cone responses, row by row.</param>
/// <param name="SourceMinimum">The darkest light of the mastering display, as a 12-bit PQ code.</param>
/// <param name="SourceMaximum">The brightest light of the mastering display, as a 12-bit PQ code.</param>
internal sealed record DolbyVisionColour(
  double[] ToNonlinear, double[] Offsets, double[] ToCone, int SourceMinimum, int SourceMaximum) {

  /// <summary>What holds for metadata without a colour part.</summary>
  internal static DolbyVisionColour Default { get; } = new(
    [9575 / 8192d, 0, 14742 / 8192d, 9575 / 8192d, -1754 / 8192d, -4383 / 8192d, 9575 / 8192d, 17372 / 8192d, 0],
    [1 / 16d, 1 / 2d, 1 / 2d],
    [5845 / 16384d, 9702 / 16384d, 837 / 16384d, 2568 / 16384d, 12256 / 16384d, 1561 / 16384d, 0, 679 / 16384d, 15705 / 16384d],
    62, 3696);
}
