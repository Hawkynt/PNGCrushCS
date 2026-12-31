namespace FileFormat.Avif.Codec;

/// <summary>
/// What AV1 7.20 keeps of a decoded frame for later ones. Nothing in it changes once the frame has been
/// decoded, so several reference slots may hold the same instance.
/// </summary>
/// <param name="Sequence">The sequence header the frame was decoded with.</param>
/// <param name="Header">The frame header: sizes, order hints, global motion, loop filter deltas,
/// segmentation features and film grain parameters.</param>
/// <param name="Picture">The reconstructed samples before film grain.</param>
/// <param name="Cdfs">The probabilities the frame ended with.</param>
/// <param name="SegmentIds">Segment of each 4x4 unit, or <c>null</c> when all are zero.</param>
/// <param name="MotionField">The motion vectors kept for the motion field projection, or <c>null</c>
/// for a frame without any.</param>
internal sealed record Av1ReferenceFrame(
  Av1SequenceHeader Sequence,
  Av1FrameHeader Header,
  Av1DecodedFrame Picture,
  Av1CdfContext Cdfs,
  byte[]? SegmentIds,
  Av1SavedMotion[]? MotionField);

/// <summary>AV1 7.19: the reference frame and motion vector saved for one 8x8 luma block. A
/// <see cref="Reference"/> of zero or less means there is none.</summary>
internal readonly record struct Av1SavedMotion(Av1MotionVector Vector, sbyte Reference);

/// <summary>A motion vector in eighths of a luma sample.</summary>
internal readonly record struct Av1MotionVector(short Row, short Col) {

  /// <summary>The value AV1 7.9.1 marks holes of the motion field with.</summary>
  public static Av1MotionVector Invalid => new(short.MinValue, short.MinValue);

  public bool IsInvalid => this.Row == short.MinValue;
}
