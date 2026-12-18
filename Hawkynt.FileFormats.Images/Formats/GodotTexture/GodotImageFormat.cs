namespace FileFormat.GodotTexture;

/// <summary>
/// Godot 4's <c>Image::Format</c>, the pixel layout of a texture's payload. Values are the engine's own
/// (<c>core/io/image.h</c>, MIT) and are stored as such in GST2 files.
/// </summary>
/// <remarks>
/// Godot 3 numbered the same enumeration differently (RGBA5551 where 4 has RGB565, the four PVRTC
/// formats before ETC, no ASTC); <see cref="GodotImageFormats.FromGodot3"/> maps a GDST value onto these.
/// </remarks>
public enum GodotImageFormat {
  L8 = 0,
  LA8 = 1,
  R8 = 2,
  RG8 = 3,
  RGB8 = 4,
  RGBA8 = 5,
  RGBA4444 = 6,
  RGB565 = 7,
  RF = 8,
  RGF = 9,
  RGBF = 10,
  RGBAF = 11,
  RH = 12,
  RGH = 13,
  RGBH = 14,
  RGBAH = 15,
  RGBE9995 = 16,
  Dxt1 = 17,
  Dxt3 = 18,
  Dxt5 = 19,
  RgtcR = 20,
  RgtcRG = 21,
  BptcRgba = 22,
  BptcRgbf = 23,
  BptcRgbfu = 24,
  Etc = 25,
  Etc2R11 = 26,
  Etc2R11S = 27,
  Etc2RG11 = 28,
  Etc2RG11S = 29,
  Etc2Rgb8 = 30,
  Etc2Rgba8 = 31,
  Etc2Rgb8A1 = 32,
  Etc2RaAsRg = 33,
  Dxt5RaAsRg = 34,
  Astc4x4 = 35,
  Astc4x4Hdr = 36,
  Astc8x8 = 37,
  Astc8x8Hdr = 38,
  R16 = 39,
  RG16 = 40,
  RGB16 = 41,
  RGBA16 = 42,
  R16I = 43,
  RG16I = 44,
  RGB16I = 45,
  RGBA16I = 46,
  Astc6x6 = 47,
  Astc6x6Hdr = 48,

  /// <summary>Godot 3's <c>FORMAT_RGBA5551</c> (value 7 there); Godot 4 has no such format.</summary>
  Rgba5551 = 0x1000,

  /// <summary>Godot 3's <c>FORMAT_PVRTC2</c>.</summary>
  Pvrtc2 = 0x1001,

  /// <summary>Godot 3's <c>FORMAT_PVRTC2A</c>.</summary>
  Pvrtc2A = 0x1002,

  /// <summary>Godot 3's <c>FORMAT_PVRTC4</c>.</summary>
  Pvrtc4 = 0x1003,

  /// <summary>Godot 3's <c>FORMAT_PVRTC4A</c>.</summary>
  Pvrtc4A = 0x1004,
}
