namespace FileFormat.PicaTexture;

/// <summary>The texel formats of the Nintendo 3DS PICA200 GPU, in its own register order.</summary>
/// <remarks>
/// CTPK stores these values as they are; BCLIM and the little-endian BFLIM number the same formats
/// differently and translate to this enum (see <c>BclimFile</c>).
/// </remarks>
public enum PicaTextureFormat : byte {
  /// <summary>32-bit RGBA, stored A, B, G, R.</summary>
  Rgba8 = 0,
  /// <summary>24-bit RGB, stored B, G, R.</summary>
  Rgb8 = 1,
  /// <summary>16-bit little-endian word, R in bits 11-15, G 6-10, B 1-5, A bit 0.</summary>
  Rgba5551 = 2,
  /// <summary>16-bit little-endian word, R in bits 11-15, G 5-10, B 0-4.</summary>
  Rgb565 = 3,
  /// <summary>16-bit little-endian word, R in bits 12-15, G 8-11, B 4-7, A 0-3.</summary>
  Rgba4 = 4,
  /// <summary>Luminance and alpha, stored A, L.</summary>
  La8 = 5,
  /// <summary>Two-channel 8-bit, stored second (green) then first (red) channel.</summary>
  HiLo8 = 6,
  /// <summary>8-bit luminance.</summary>
  L8 = 7,
  /// <summary>8-bit alpha.</summary>
  A8 = 8,
  /// <summary>Luminance in the high nibble, alpha in the low nibble.</summary>
  La4 = 9,
  /// <summary>4-bit luminance, low nibble first.</summary>
  L4 = 10,
  /// <summary>4-bit alpha, low nibble first.</summary>
  A4 = 11,
  /// <summary>ETC1, each 64-bit block stored little-endian, four blocks per 8x8 tile.</summary>
  Etc1 = 12,
  /// <summary>ETC1 with a 64-bit block of 4-bit alpha ahead of every colour block.</summary>
  Etc1A4 = 13,
}
