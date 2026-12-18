namespace FileFormat.Gx2;

/// <summary>The Wii U GX2 / R600 AddrLib surface tile modes (GX2TileMode, the same values as AddrTileMode).</summary>
public enum Gx2TileMode {
  /// <summary>Linear, no alignment (ADDR_TM_LINEAR_GENERAL); GX2 calls it the default.</summary>
  LinearGeneral = 0x0,
  /// <summary>Linear with pitch aligned to the pipe interleave.</summary>
  LinearAligned = 0x1,
  /// <summary>8x8 micro tiles in rows.</summary>
  Tiled1DThin1 = 0x2,
  /// <summary>8x8x4 micro tiles in rows.</summary>
  Tiled1DThick = 0x3,
  /// <summary>Macro tiles spread over pipes and banks, aspect 1.</summary>
  Tiled2DThin1 = 0x4,
  /// <summary>Macro tiles, aspect 2.</summary>
  Tiled2DThin2 = 0x5,
  /// <summary>Macro tiles, aspect 4.</summary>
  Tiled2DThin4 = 0x6,
  /// <summary>Thick macro tiles.</summary>
  Tiled2DThick = 0x7,
  /// <summary>Bank-swapped macro tiles, aspect 1.</summary>
  Tiled2BThin1 = 0x8,
  /// <summary>Bank-swapped macro tiles, aspect 2.</summary>
  Tiled2BThin2 = 0x9,
  /// <summary>Bank-swapped macro tiles, aspect 4.</summary>
  Tiled2BThin4 = 0xA,
  /// <summary>Bank-swapped thick macro tiles.</summary>
  Tiled2BThick = 0xB,
  /// <summary>Macro tiles rotated per slice.</summary>
  Tiled3DThin1 = 0xC,
  /// <summary>Thick macro tiles rotated per slice.</summary>
  Tiled3DThick = 0xD,
  /// <summary>Bank-swapped macro tiles rotated per slice.</summary>
  Tiled3BThin1 = 0xE,
  /// <summary>Bank-swapped thick macro tiles rotated per slice.</summary>
  Tiled3BThick = 0xF,
  /// <summary>GX2_TILE_MODE_LINEAR_SPECIAL: linear with the pitch equal to the width.</summary>
  LinearSpecial = 0x10,
}
