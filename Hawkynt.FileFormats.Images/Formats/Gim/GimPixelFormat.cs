namespace FileFormat.Gim;

/// <summary>The pixel and palette formats a GIM image or palette block names, as PuyoTools numbers them.</summary>
public enum GimPixelFormat : ushort {
  /// <summary>16-bit, red in the low five bits, then six of green and five of blue.</summary>
  Rgba5650 = 0x0000,
  /// <summary>16-bit, five bits each of red, green and blue from the bottom, alpha in the top bit.</summary>
  Rgba5551 = 0x0001,
  /// <summary>16-bit, four bits each of red, green, blue and alpha from the bottom.</summary>
  Rgba4444 = 0x0002,
  /// <summary>32-bit, bytes red, green, blue, alpha.</summary>
  Rgba8888 = 0x0003,
  /// <summary>4-bit palette index, the left pixel in the low nibble.</summary>
  Index4 = 0x0004,
  /// <summary>8-bit palette index.</summary>
  Index8 = 0x0005,
  /// <summary>16-bit little-endian palette index.</summary>
  Index16 = 0x0006,
  /// <summary>32-bit little-endian palette index.</summary>
  Index32 = 0x0007,
  /// <summary>DXT1 in the PSP block order (indices before endpoints).</summary>
  Dxt1 = 0x0008,
  /// <summary>DXT3 in the PSP block order (colour half before alpha half).</summary>
  Dxt3 = 0x0009,
  /// <summary>DXT5 in the PSP block order (colour half, alpha indices, then alpha endpoints).</summary>
  Dxt5 = 0x000A,
  /// <summary>The extended-flag form of <see cref="Dxt1"/>; decoded alike.</summary>
  Dxt1Ext = 0x0108,
  /// <summary>The extended-flag form of <see cref="Dxt3"/>; decoded alike.</summary>
  Dxt3Ext = 0x0109,
  /// <summary>The extended-flag form of <see cref="Dxt5"/>; decoded alike.</summary>
  Dxt5Ext = 0x010A,
}
