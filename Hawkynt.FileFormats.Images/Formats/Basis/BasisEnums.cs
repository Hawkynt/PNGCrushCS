using System;

namespace FileFormat.Basis;

/// <summary>What the blocks of a .basis file are (<c>basis_tex_format</c> in basisu_file_headers.h).</summary>
public enum BasisTextureFormat {
  /// <summary>ETC1S with Basis' LZ-style endpoint and selector codebooks ("BasisLZ").</summary>
  Etc1s = 0,
  /// <summary>UASTC LDR 4x4: 128-bit blocks transcodable to ASTC, BC7 and the rest.</summary>
  UastcLdr4x4 = 1,
  /// <summary>UASTC HDR 4x4: standard ASTC HDR 4x4 blocks restricted to what transcodes to BC6H.</summary>
  UastcHdr4x4 = 2,
  /// <summary>Plain ASTC HDR 6x6 blocks.</summary>
  AstcHdr6x6 = 3,
  /// <summary>UASTC HDR 6x6 "intermediate": a supercompressed stream transcoded to ASTC HDR 6x6.</summary>
  UastcHdr6x6Intermediate = 4,
  XuastcLdr4x4 = 5, XuastcLdr5x4 = 6, XuastcLdr5x5 = 7, XuastcLdr6x5 = 8,
  XuastcLdr6x6 = 9, XuastcLdr8x5 = 10, XuastcLdr8x6 = 11, XuastcLdr10x5 = 12,
  XuastcLdr10x6 = 13, XuastcLdr8x8 = 14, XuastcLdr10x8 = 15, XuastcLdr10x10 = 16,
  XuastcLdr12x10 = 17, XuastcLdr12x12 = 18,
  AstcLdr4x4 = 19, AstcLdr5x4 = 20, AstcLdr5x5 = 21, AstcLdr6x5 = 22,
  AstcLdr6x6 = 23, AstcLdr8x5 = 24, AstcLdr8x6 = 25, AstcLdr10x5 = 26,
  AstcLdr10x6 = 27, AstcLdr8x8 = 28, AstcLdr10x8 = 29, AstcLdr10x10 = 30,
  AstcLdr12x10 = 31, AstcLdr12x12 = 32,
  /// <summary>XUBC7: supercompressed BC7.</summary>
  Xubc7 = 33,
}

/// <summary>How the images of a .basis file relate to each other (<c>basis_texture_type</c>).</summary>
public enum BasisTextureType {
  /// <summary>Independent 2D images, each with its own size and mip chain.</summary>
  Texture2D = 0,
  /// <summary>Layers of one 2D array texture, all the same size.</summary>
  Texture2DArray = 1,
  /// <summary>Cubemap faces, six per cube, in +X -X +Y -Y +Z -Z order.</summary>
  CubemapArray = 2,
  /// <summary>Video frames; after the first, ETC1S frames may reuse blocks of the frame before.</summary>
  VideoFrames = 3,
  /// <summary>The Z slices of a 3D texture.</summary>
  Volume = 4,
}

/// <summary>The header's <c>m_flags</c> bits (<c>basis_header_flags</c>).</summary>
[Flags]
public enum BasisHeaderFlags {
  None = 0,
  /// <summary>Always set for ETC1S files, never for the others.</summary>
  Etc1s = 1,
  /// <summary>The picture was flipped vertically before encoding.</summary>
  YFlipped = 2,
  /// <summary>ETC1S only: every other slice carries the alpha channel.</summary>
  HasAlphaSlices = 4,
  /// <summary>The ETC1S codebooks live in another file.</summary>
  UsesGlobalCodebook = 8,
  /// <summary>The colour data is sRGB rather than linear.</summary>
  Srgb = 16,
}
