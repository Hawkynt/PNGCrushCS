namespace FileFormat.Avif.Codec;

/// <summary>AV1 5.9.30 film_grain_params(): what the synthesis of 7.18.3 needs besides the picture.</summary>
/// <param name="Seed"><c>grain_seed</c>.</param>
/// <param name="PointsY">Scaling function of luma as (value, scaling) pairs.</param>
/// <param name="ChromaScalingFromLuma">Whether chroma noise is scaled by the luma function.</param>
/// <param name="PointsCb">Scaling function of the first chroma plane.</param>
/// <param name="PointsCr">Scaling function of the second chroma plane.</param>
/// <param name="ScalingShift"><c>grain_scaling_minus_8</c> plus 8.</param>
/// <param name="ArCoeffLag">Reach of the auto-regressive filter.</param>
/// <param name="ArCoeffsY">Filter coefficients of luma, sign restored.</param>
/// <param name="ArCoeffsCb">Filter coefficients of the first chroma plane.</param>
/// <param name="ArCoeffsCr">Filter coefficients of the second chroma plane.</param>
/// <param name="ArCoeffShift"><c>ar_coeff_shift_minus_6</c> plus 6.</param>
/// <param name="GrainScaleShift">Down-scaling of the Gaussian numbers.</param>
/// <param name="CbMult"><c>cb_mult</c>.</param>
/// <param name="CbLumaMult"><c>cb_luma_mult</c>.</param>
/// <param name="CbOffset"><c>cb_offset</c>.</param>
/// <param name="CrMult"><c>cr_mult</c>.</param>
/// <param name="CrLumaMult"><c>cr_luma_mult</c>.</param>
/// <param name="CrOffset"><c>cr_offset</c>.</param>
/// <param name="Overlap">Whether neighbouring noise blocks are blended.</param>
/// <param name="ClipToRestrictedRange">Whether the result keeps to the studio range.</param>
internal sealed record Av1FilmGrainParams(
  int Seed,
  (byte Value, byte Scaling)[] PointsY,
  bool ChromaScalingFromLuma,
  (byte Value, byte Scaling)[] PointsCb,
  (byte Value, byte Scaling)[] PointsCr,
  int ScalingShift,
  int ArCoeffLag,
  sbyte[] ArCoeffsY,
  sbyte[] ArCoeffsCb,
  sbyte[] ArCoeffsCr,
  int ArCoeffShift,
  int GrainScaleShift,
  int CbMult,
  int CbLumaMult,
  int CbOffset,
  int CrMult,
  int CrLumaMult,
  int CrOffset,
  bool Overlap,
  bool ClipToRestrictedRange);
