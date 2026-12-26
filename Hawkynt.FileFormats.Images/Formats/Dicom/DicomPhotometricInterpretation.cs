namespace FileFormat.Dicom;

/// <summary>DICOM photometric interpretation values (PS3.3 C.7.6.3.1.2).</summary>
public enum DicomPhotometricInterpretation {

  /// <summary>Greyscale, the lowest value white.</summary>
  Monochrome1 = 0,

  /// <summary>Greyscale, the lowest value black.</summary>
  Monochrome2 = 1,

  /// <summary>Red, green and blue samples.</summary>
  Rgb = 2,

  /// <summary>One sample a pixel indexing the Red, Green and Blue Palette Color Lookup Tables.</summary>
  PaletteColor = 3,

  /// <summary>Full-range YCbCr (BT.601 matrix, chroma centred on half the range).</summary>
  YbrFull = 4,

  /// <summary>
  /// Full-range YCbCr with chroma halved horizontally. Native pixel data of this kind is read into
  /// full-resolution <see cref="YbrFull"/>; the writer refuses it.
  /// </summary>
  YbrFull422 = 5,

  /// <summary>Partial-range (studio swing) YCbCr, chroma halved horizontally when stored. The reader hands it out at full resolution.</summary>
  YbrPartial422 = 6,

  /// <summary>Partial-range YCbCr, chroma halved both ways; only ever inside a compressed frame.</summary>
  YbrPartial420 = 7,

  /// <summary>JPEG 2000 irreversible colour transform; the decoder undoes it, so pictures read in come out <see cref="Rgb"/>.</summary>
  YbrIct = 8,

  /// <summary>JPEG 2000 reversible colour transform; the decoder undoes it, so pictures read in come out <see cref="Rgb"/>.</summary>
  YbrRct = 9,
}
