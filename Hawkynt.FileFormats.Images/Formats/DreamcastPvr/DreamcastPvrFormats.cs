namespace FileFormat.DreamcastPvr;

/// <summary>The pixel format in byte 8 of the PVRT chunk: the PowerVR2 texel or palette entry format.</summary>
public enum DreamcastPvrPixelFormat : byte {
  Argb1555 = 0x00,
  Rgb565 = 0x01,
  Argb4444 = 0x02,
  Yuv422 = 0x03,

  /// <summary>A spherical normal: azimuth in the low byte, inverted polar angle in the high byte.</summary>
  Bump = 0x04,

  /// <summary>Palette entries only, four bytes each (B, G, R, A).</summary>
  Argb8888 = 0x06,
}

/// <summary>The data format in byte 9 of the PVRT chunk: how the texels are laid out.</summary>
public enum DreamcastPvrDataFormat : byte {
  SquareTwiddled = 0x01,
  SquareTwiddledMipmaps = 0x02,
  Vq = 0x03,
  VqMipmaps = 0x04,
  Index4 = 0x05,
  Index4Mipmaps = 0x06,
  Index8 = 0x07,
  Index8Mipmaps = 0x08,
  Rectangle = 0x09,
  RectangleMipmaps = 0x0A,
  Stride = 0x0B,
  StrideMipmaps = 0x0C,
  RectangleTwiddled = 0x0D,
  SmallVq = 0x10,
  SmallVqMipmaps = 0x11,

  /// <summary>Square twiddled with mipmaps whose 1x1 level is padded to the size of a 2x2 one (Sonic Adventure 2).</summary>
  SquareTwiddledMipmapsAlt = 0x12,
}
