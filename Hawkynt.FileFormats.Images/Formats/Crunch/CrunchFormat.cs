namespace FileFormat.Crunch;

/// <summary>The block format a crunch stream transcodes to, the <c>format</c> byte of the header.</summary>
/// <remarks>
/// Values as <c>crn_format</c> in <c>crnlib.h</c>. Binomial's crunch defines 0 to 10; Unity's fork
/// adds the ETC2 formats 11 to 14 and is the only one that can actually transcode 10 and up.
/// </remarks>
public enum CrunchFormat : byte {
  Dxt1 = 0,
  Dxt3 = 1,
  Dxt5 = 2,

  /// <summary>DXT5 holding luma in alpha and the two chroma differences in red and green.</summary>
  Dxt5CCxY = 3,

  /// <summary>DXT5 holding a normal map's X in alpha and Y in green.</summary>
  Dxt5xGxR = 4,

  /// <summary>DXT5 holding red in alpha, green and blue in place, no alpha.</summary>
  Dxt5xGBR = 5,

  /// <summary>DXT5 holding red in alpha and alpha in red.</summary>
  Dxt5AGBR = 6,

  /// <summary>Two DXT5 alpha blocks, X first (DXN, BC5).</summary>
  DxnXY = 7,

  /// <summary>Two DXT5 alpha blocks, Y first (ATI 3Dc).</summary>
  DxnYX = 8,

  /// <summary>One DXT5 alpha block (BC4).</summary>
  Dxt5A = 9,

  Etc1 = 10,
  Etc2 = 11,
  Etc2A = 12,

  /// <summary>ETC1 blocks without sub-block endpoints.</summary>
  Etc1S = 13,

  /// <summary>ETC2 RGBA blocks without sub-block endpoints or flipped alpha selectors.</summary>
  Etc2AS = 14,
}
