namespace FileFormat.Codecs;

/// <summary>Controls the SMPTE VC-2 high-quality stream <see cref="DiracVideoEncoder"/> writes.</summary>
public sealed record DiracEncoderOptions {

  /// <summary>
  /// The wavelet filter, by ST 2042-1 Table 15 index: 0 Deslauriers-Dubuc (9,7), 1 LeGall (5,3),
  /// 2 Deslauriers-Dubuc (13,7), 3 Haar without shift, 4 Haar with one shift, 5 Fidelity, 6 Daubechies (9,7).
  /// </summary>
  public int Wavelet { get; init; } = 1;

  /// <summary>Transform levels, 0 to 8. Up to 4 levels the default quantisation matrix of Annex D is used; beyond, a flat one is written.</summary>
  public int Depth { get; init; } = 3;

  /// <summary>
  /// The filter along the rows when it is another than <see cref="Wavelet"/>, which then runs down the columns
  /// only; <see langword="null"/> for the same one. Needs VC-2 version 3, which FFmpeg does not decode.
  /// </summary>
  public int? HorizontalWavelet { get; init; }

  /// <summary>
  /// Further transform levels that halve the width alone, at most 8 together with <see cref="Depth"/>. Suits
  /// fields and wide pictures cut into low slices. Needs VC-2 version 3, which FFmpeg does not decode.
  /// </summary>
  public int HorizontalDepth { get; init; }

  /// <summary>
  /// When positive, each picture is cut into fragments of up to this many slices (ST 2042-1 clause 14), so a
  /// sender need not hold a whole picture; 0 writes whole pictures. Needs VC-2 version 3, which FFmpeg does not decode.
  /// </summary>
  public int SlicesPerFragment { get; init; }

  internal int RowWavelet => this.HorizontalWavelet ?? this.Wavelet;

  /// <summary>ST 2042-1 11.2.2: version 3 only for a stream that uses what version 3 brought, else 2 for its high-quality pictures.</summary>
  internal int MajorVersion => this.SlicesPerFragment > 0 || this.HorizontalDepth > 0 || this.RowWavelet != this.Wavelet ? 3 : 2;

  /// <summary>
  /// The quantisation index every slice is coded with, 0 to 255; 0 is lossless with every filter, and
  /// each further 4 halves the precision of the coefficients.
  /// </summary>
  public int Quantiser { get; init; }

  /// <summary>
  /// When positive, a size budget in bits per picture sample: each slice then takes the lowest
  /// quantisation index at or above <see cref="Quantiser"/> whose coded size fits its share.
  /// </summary>
  public double BitsPerPixel { get; init; }

  /// <summary>Nominal slice width in luma samples; the picture is cut into whole numbers of slices near it.</summary>
  public int SliceWidth { get; init; } = 32;

  /// <summary>Nominal slice height in luma samples.</summary>
  public int SliceHeight { get; init; } = 16;

  /// <summary>
  /// Code each frame as two fields (picture coding mode 1), the top field first. FFmpeg does not decode
  /// field-coded VC-2; the reference decoder of ST 2042-1 does.
  /// </summary>
  public bool FieldCoding { get; init; }
}
