namespace FileFormat.PvrLegacy;

/// <summary>The pixel type in the low byte of a legacy PVR header's format word.</summary>
/// <remarks>
/// Values as Imagination's <c>texture_legacy::PixelFormat</c> (PowerVR Native SDK,
/// <c>FileDefinesPVR.h</c>). Only the types this reader decodes, or refuses by name, are listed;
/// see SPEC.md for the full table.
/// </remarks>
public enum PvrLegacyPixelType : byte {
  MglArgb4444 = 0x00,
  MglArgb1555 = 0x01,
  MglRgb565 = 0x02,
  MglRgb555 = 0x03,
  MglRgb888 = 0x04,
  MglArgb8888 = 0x05,
  MglArgb8332 = 0x06,
  MglI8 = 0x07,
  MglAi88 = 0x08,
  Mgl1Bpp = 0x09,
  MglVy1uy0 = 0x0A,
  MglY1vy0u = 0x0B,
  MglPvrtc2 = 0x0C,
  MglPvrtc4 = 0x0D,

  GlRgba4444 = 0x10,
  GlRgba5551 = 0x11,
  GlRgba8888 = 0x12,
  GlRgb565 = 0x13,
  GlRgb555 = 0x14,
  GlRgb888 = 0x15,
  GlI8 = 0x16,
  GlAi88 = 0x17,
  GlPvrtc2 = 0x18,
  GlPvrtc4 = 0x19,
  GlBgra8888 = 0x1A,
  GlA8 = 0x1B,
  GlPvrtcII4 = 0x1C,
  GlPvrtcII2 = 0x1D,

  D3dDxt1 = 0x20,
  D3dDxt2 = 0x21,
  D3dDxt3 = 0x22,
  D3dDxt4 = 0x23,
  D3dDxt5 = 0x24,

  Etc1 = 0x36,
}
