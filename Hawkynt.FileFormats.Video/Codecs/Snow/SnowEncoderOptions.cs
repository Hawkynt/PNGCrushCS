namespace FileFormat.Codecs;

/// <summary>How a Snow stream is written.</summary>
/// <remarks>
/// The members marked internal choose header values FFmpeg's encoder never varies — the motion
/// filter, the per-frame context reset, the wavelet depth — so that the corners of the format the
/// decoder must handle can be produced on purpose and checked against FFmpeg's decoder.
/// </remarks>
public sealed record SnowEncoderOptions {

  /// <summary>Lossless 5/3 coding (FFmpeg's <c>-qscale 0</c> / qlog -128); every pixel round-trips.</summary>
  public bool Lossless { get; init; } = true;

  /// <summary>The 9/7 wavelet for lossy coding; the 5/3 when false. Lossless coding always uses the 5/3.</summary>
  public bool Wavelet97 { get; init; } = true;

  /// <summary>The quantiser scale of lossy coding, FFmpeg's <c>-qscale</c>: 1 (finest) to 31.</summary>
  public int Quality { get; init; } = 4;

  /// <summary>Every how many frames a keyframe is written; 1 writes keyframes only.</summary>
  public int KeyFrameInterval { get; init; } = 12;

  /// <summary>Whether inter frames search for motion; without it every inter block points straight back.</summary>
  public bool MotionSearch { get; init; } = true;

  /// <summary>
  /// A motion filter other than the default six taps (40, -10, 2): up to two outer coefficients of
  /// one half, outermost first; the centre tap makes the half add up to 32.
  /// </summary>
  internal int[]? MotionFilter { get; init; }

  /// <summary>Whether the diagonal half-pixel position is interpolated; false blends four samples instead.</summary>
  internal bool DiagonalMotion { get; init; } = true;

  /// <summary>Whether every frame resets the adaptive contexts, as the header's <c>always_reset</c> says.</summary>
  internal bool AlwaysReset { get; init; }

  /// <summary>The most wavelet decompositions to use, at most 5 as FFmpeg's encoder does.</summary>
  internal int MaxDecompositions { get; init; } = 5;

  /// <summary>Whether blocks whose prediction is poor are coded as flat intra blocks.</summary>
  internal bool IntraBlocks { get; init; } = true;
}
