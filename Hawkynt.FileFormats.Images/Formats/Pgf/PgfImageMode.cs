namespace FileFormat.Pgf;

/// <summary>The image modes a PGF header names; the values are Adobe's, with libpgf's own extensions from 17.</summary>
public enum PgfImageMode : byte {
  Bitmap = 0,
  GrayScale = 1,
  IndexedColor = 2,
  RgbColor = 3,
  CmykColor = 4,
  HslColor = 5,
  HsbColor = 6,
  LabColor = 9,
  Gray16 = 10,
  Rgb48 = 11,
  Lab48 = 12,
  Cmyk64 = 13,
  Rgba = 17,
  Gray32 = 18,
  Rgb12 = 19,
  Rgb16 = 20,
}
