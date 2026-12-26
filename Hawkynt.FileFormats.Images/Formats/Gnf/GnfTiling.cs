using System;
using FileFormat.Codecs.ConsoleTextures;

namespace FileFormat.Gnf;

/// <summary>
/// The PS4 (Liverpool) tile-mode table and the surface layout of a GNF texture: where each mip level
/// starts, how its rows are padded and how an element's byte offset is found inside it.
/// </summary>
/// <remarks>
/// The per-mode values (array mode, micro tile order, pipe layout, sample split, depth tile split) and
/// the macro-tile-mode bank tables are constants read from shadPS4's <c>tiling.cpp</c> (GPL-2.0, facts
/// only); the level layout follows the rules addrlib (MIT) applies to SI/CI surfaces
/// (<c>HwlGetPitchAlignmentLinear</c>, <c>HwlGetSizeAdjustmentLinear</c>,
/// <c>HwlGetSizeAdjustmentMicroTiled</c>, macro tiles padded to whole tiles) with levels stored one
/// after another, every slice of a level together, as shadPS4's <c>ComputeImageSize</c> lays them out.
/// </remarks>
internal static class GnfTiling {

  /// <summary>How one tile mode stores elements.</summary>
  internal enum Layout {
    /// <summary>Rows at a pitch aligned for the pipe interleave.</summary>
    LinearAligned,
    /// <summary>Rows at the width, no padding.</summary>
    LinearGeneral,
    /// <summary>8×8 (×thickness) micro tiles in rows (1D tiling).</summary>
    Micro,
    /// <summary>Micro tiles spread over pipes and banks (2D, 3D and PRT tiling).</summary>
    Macro,
  }

  /// <summary>One PS4 tile mode's parameters.</summary>
  internal readonly record struct TileMode(
    Layout Layout, int Thickness, TextureSwizzle.GcnMicroTileType? MicroType, bool IsDepth,
    TextureSwizzle.GcnPipeConfig PipeConfig, TextureSwizzle.GcnMacroRotation Rotation, int SampleSplit, int DepthTileSplit);

  private const TextureSwizzle.GcnMicroTileType Display = TextureSwizzle.GcnMicroTileType.Displayable;
  private const TextureSwizzle.GcnMicroTileType Thin = TextureSwizzle.GcnMicroTileType.NonDisplayable;
  private const TextureSwizzle.GcnPipeConfig P16x16 = TextureSwizzle.GcnPipeConfig.P8_32x32_16x16;
  private const TextureSwizzle.GcnPipeConfig P8x16 = TextureSwizzle.GcnPipeConfig.P8_32x32_8x16;
  private const TextureSwizzle.GcnMacroRotation TwoD = TextureSwizzle.GcnMacroRotation.TwoD;
  private const TextureSwizzle.GcnMacroRotation ThreeD = TextureSwizzle.GcnMacroRotation.ThreeD;
  private const TextureSwizzle.GcnMacroRotation Prt = TextureSwizzle.GcnMacroRotation.Prt;
  private const TextureSwizzle.GcnMacroRotation Prt2D = TextureSwizzle.GcnMacroRotation.Prt2D;
  private const TextureSwizzle.GcnMacroRotation Prt3D = TextureSwizzle.GcnMacroRotation.Prt3D;

  private static TileMode _Linear(Layout layout) => new(layout, 1, Display, false, TextureSwizzle.GcnPipeConfig.P2, TwoD, 1, 64);
  private static TileMode _Micro(int thickness, TextureSwizzle.GcnMicroTileType? type, bool depth = false) => new(Layout.Micro, thickness, type, depth, P16x16, TwoD, 1, 64);
  private static TileMode _Macro(int thickness, TextureSwizzle.GcnMicroTileType? type, TextureSwizzle.GcnPipeConfig pipes, TextureSwizzle.GcnMacroRotation rotation, int sampleSplit, int depthSplit = 0)
    => new(Layout.Macro, thickness, type, depthSplit != 0, pipes, rotation, sampleSplit, depthSplit == 0 ? 64 : depthSplit);

  /// <summary>The 32 PS4 tile-mode indices; <see langword="null"/> for the unused ones (27–30).</summary>
  private static readonly TileMode?[] _modes = [
    _Macro(1, Thin, P16x16, TwoD, 1, 64),      // 0 depth 2D thin, 64-byte tile split
    _Macro(1, Thin, P16x16, TwoD, 1, 128),     // 1
    _Macro(1, Thin, P16x16, TwoD, 1, 256),     // 2
    _Macro(1, Thin, P16x16, TwoD, 1, 512),     // 3
    _Macro(1, Thin, P16x16, TwoD, 1, 1024),    // 4
    _Micro(1, Thin, true),                     // 5 depth 1D thin
    _Macro(1, Thin, P16x16, Prt2D, 1, 256),    // 6 depth 2D thin PRT
    _Macro(1, Thin, P16x16, Prt2D, 1, 1024),   // 7
    _Linear(Layout.LinearAligned),             // 8 display linear aligned
    _Micro(1, Display),                        // 9 display 1D thin
    _Macro(1, Display, P16x16, TwoD, 2),       // 10 display 2D thin
    _Macro(1, Display, P8x16, Prt, 2),         // 11 display thin PRT
    _Macro(1, Display, P16x16, Prt2D, 2),      // 12 display 2D thin PRT
    _Micro(1, Thin),                           // 13 thin 1D thin
    _Macro(1, Thin, P16x16, TwoD, 2),          // 14 thin 2D thin
    _Macro(1, Thin, P8x16, ThreeD, 2),         // 15 thin 3D thin
    _Macro(1, Thin, P8x16, Prt, 2),            // 16 thin thin PRT
    _Macro(1, Thin, P16x16, Prt2D, 2),         // 17 thin 2D thin PRT
    _Macro(1, Thin, P16x16, Prt3D, 2),         // 18 thin 3D thin PRT
    _Micro(4, null),                           // 19 thick 1D thick
    _Macro(4, null, P16x16, TwoD, 1),          // 20 thick 2D thick
    _Macro(4, null, P8x16, ThreeD, 1),         // 21 thick 3D thick
    _Macro(4, null, P8x16, Prt, 1),            // 22 thick thick PRT
    _Macro(4, null, P16x16, Prt2D, 1),         // 23 thick 2D thick PRT
    _Macro(4, null, P8x16, Prt3D, 1),          // 24 thick 3D thick PRT
    _Macro(8, null, P16x16, TwoD, 1),          // 25 thick 2D extra thick
    _Macro(8, null, P8x16, ThreeD, 1),         // 26 thick 3D extra thick
    null, null, null, null,
    _Linear(Layout.LinearGeneral),             // 31 display linear general
  ];

  /// <summary>Bank height, bank count and macro-tile aspect of the sixteen macro tile modes (bank width is always one).</summary>
  private static readonly (int BankHeight, int Banks, int Aspect)[] _macroModes = [
    (4, 16, 4), (2, 16, 2), (1, 16, 2), (1, 16, 2), (1, 8, 1), (1, 4, 1), (1, 2, 1), (1, 2, 1),
    (8, 16, 4), (4, 16, 4), (2, 16, 2), (1, 16, 2), (1, 8, 1), (1, 4, 1), (1, 2, 1), (1, 2, 1),
  ];

  /// <summary>The parameters of a tile-mode index.</summary>
  /// <exception cref="NotSupportedException">The index is not a PS4 tile mode.</exception>
  internal static TileMode Mode(int index)
    => index is >= 0 and < 32 && _modes[index] is { } mode ? mode : throw new NotSupportedException($"GNF tile mode {index} is not a PS4 tile mode.");

  /// <summary>Looks up a tile-mode index without throwing.</summary>
  internal static bool TryMode(int index, out TileMode mode) {
    mode = index is >= 0 and < 32 && _modes[index] is { } found ? found : default;
    return index is >= 0 and < 32 && _modes[index] != null;
  }

  /// <summary>The bank and pipe parameters of a macro-tiled mode for one element size (single sample).</summary>
  internal static TextureSwizzle.GcnMacroTileInfo MacroInfo(TileMode mode, int bitsPerElement) {
    var tileBytes1x = bitsPerElement * 64 * mode.Thickness / 8;
    var tileSplit = Math.Min(1024, mode.IsDepth ? mode.DepthTileSplit : Math.Max(256, mode.SampleSplit * tileBytes1x));
    var tileBytes = Math.Min(tileSplit, tileBytes1x);
    var index = TextureSwizzle.Log2(Math.Max(1, tileBytes / 64));
    if (mode.Rotation is Prt or Prt2D or Prt3D)
      index += 8;

    var (bankHeight, banks, aspect) = _macroModes[index];
    return new(mode.PipeConfig, banks, 1, bankHeight, aspect, tileSplit, mode.Rotation, mode.Thickness, mode.MicroType);
  }

  /// <summary>One mip level of a texture: where it starts and how it is laid out.</summary>
  internal readonly record struct Level(long Offset, long Size, int Pitch, int Height, int Slices, Layout Layout, int Thickness, long SliceBytes);

  /// <summary>Computes every level's place in the texture data.</summary>
  /// <param name="mode">The texture's tile mode.</param>
  /// <param name="bits">Bits per element (per 4×4 block for block formats).</param>
  /// <param name="isBlock">Whether elements are 4×4 blocks.</param>
  /// <param name="pitch">The descriptor's pitch in texels.</param>
  /// <param name="height">Texture height in texels.</param>
  /// <param name="depth">Depth in texels (1 unless 3D).</param>
  /// <param name="layers">Stored array slices (cube faces count six per cube; already padded to a power of two when <paramref name="pow2"/>).</param>
  /// <param name="levels">Number of mip levels.</param>
  /// <param name="pow2">Whether each level is padded to power-of-two sizes.</param>
  internal static Level[] Levels(TileMode mode, int bits, bool isBlock, int pitch, int height, int depth, int layers, int levels, bool pow2) {
    var result = new Level[levels];
    long offset = 0;
    var bytes = bits / 8;
    for (var level = 0; level < levels; ++level) {
      var w = pitch >> level;
      var h = height >> level;
      if (isBlock) {
        w = (w + 3) / 4;
        h = (h + 3) / 4;
      }

      w = Math.Max(w, 1);
      h = Math.Max(h, 1);
      var d = Math.Max(depth >> level, 1);
      if (pow2) {
        w = TextureSwizzle.NextPowerOfTwo(w);
        h = TextureSwizzle.NextPowerOfTwo(h);
        d = TextureSwizzle.NextPowerOfTwo(d);
      }

      int levelPitch, levelHeight, thickness = 1;
      long sliceBytes;
      Layout layout;
      switch (mode.Layout) {
        case Layout.LinearGeneral:
          (levelPitch, levelHeight, layout) = (w, h, Layout.LinearGeneral);
          sliceBytes = (long)w * h * bytes;
          break;
        case Layout.LinearAligned: {
          // addrlib HwlGetPitchAlignmentLinear / HwlGetSizeAdjustmentLinear.
          var pitchAlign = Math.Max(8, 64 / bytes);
          var sliceAlign = Math.Max(64, 256 / bytes);
          levelPitch = _Align(w, pitchAlign);
          while ((long)levelPitch * h % sliceAlign != 0)
            levelPitch += pitchAlign;
          (levelHeight, layout) = (h, Layout.LinearAligned);
          sliceBytes = (long)levelPitch * h * bytes;
          break;
        }
        default: {
          var info = mode.Layout == Layout.Macro ? MacroInfo(mode, bits) : default;
          if (mode.Layout == Layout.Macro && (level == 0 || (w >= info.MacroTileWidth && h >= info.MacroTileHeight))) {
            (layout, thickness) = (Layout.Macro, mode.Thickness);
            levelPitch = _Align(w, info.MacroTileWidth);
            levelHeight = _Align(h, info.MacroTileHeight);
          } else {
            // addrlib HwlGetSizeAdjustmentMicroTiled: slices of whole 256-byte units.
            (layout, thickness) = (Layout.Micro, Math.Min(mode.Thickness, 4));
            levelPitch = _Align(w, 8);
            levelHeight = _Align(h, 8);
            while ((long)levelPitch * levelHeight * bytes * thickness % 256 != 0)
              levelPitch += 8;
          }

          sliceBytes = (long)levelPitch * levelHeight * bytes;
          break;
        }
      }

      var slices = d * layers;
      slices += -slices & (thickness - 1);
      var size = sliceBytes * slices;
      result[level] = new(offset, size, levelPitch, levelHeight, slices, layout, thickness, sliceBytes);
      offset += size;
    }

    return result;
  }

  /// <summary>The byte offset of element (x, y) of slice <paramref name="slice"/> inside its level.</summary>
  internal static long Offset(TileMode mode, in Level level, int bits, int x, int y, int slice) {
    switch (level.Layout) {
      case Layout.LinearAligned:
      case Layout.LinearGeneral:
        return slice * level.SliceBytes + ((long)y * level.Pitch + x) * (bits / 8);
      case Layout.Micro:
        return TextureSwizzle.GcnMicroTiledOffset(x, y, slice, level.Pitch, level.Height, bits, level.Thickness, mode.MicroType);
      default:
        return TextureSwizzle.GcnMacroTiledOffset(x, y, slice, level.Pitch, level.Height, bits, MacroInfo(mode, bits));
    }
  }

  private static int _Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
