using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Gx2;

/// <summary>The R600 AddrLib surface layout of the Wii U GPU: surface sizes and tiled element addresses.</summary>
/// <remarks>
/// <para>
/// Converted from ScanMountGoat's wiiu_swizzle (MIT), itself a translation of AMD's R600 AddrLib as
/// kept by decaf-emu (AMD's MIT-style licence), with the Wii U configuration constants from Cemu
/// (MPL-2.0); see THIRD-PARTY-NOTICE.Gx2.txt. Only the colour-surface paths are carried across:
/// depth (non-displayable tiling with compressed Z) and multisampled surfaces are not.
/// </para>
/// <para>
/// Widths, heights and pitches are counted in elements: pixels for the uncompressed formats, 4x4
/// blocks for BC1-BC5, with <c>bitsPerElement</c> the size of one element.
/// </para>
/// </remarks>
public static class Gx2AddrLib {

  // Cemu's Wii U configuration of the R600 address library.
  private const int _Banks = 4;
  private const int _Pipes = 2;
  private const int _PipeInterleaveBytes = 256;
  private const int _SplitSize = 2048;
  private const int _RowSize = 2048;
  private const int _SwapSize = 256;

  private const int _MicroTileWidth = 8;
  private const int _MicroTileHeight = 8;
  private const int _ThickTileThickness = 4;
  private const int _MicroTilePixels = _MicroTileWidth * _MicroTileHeight;

  /// <summary>The bank permutation applied across bank-swapped macro tile columns.</summary>
  private static readonly int[] _BankSwapOrder = [0, 1, 3, 2, 6, 7, 5, 4, 0, 0];

  /// <summary>The padded geometry AddrLib assigns one mip level of a surface.</summary>
  /// <param name="TileMode">The tile mode the level actually uses; small levels fall back to micro tiling.</param>
  /// <param name="Pitch">Padded width in elements.</param>
  /// <param name="Height">Padded height in elements.</param>
  /// <param name="Depth">Padded slice count.</param>
  /// <param name="Size">Bytes the level occupies.</param>
  public readonly record struct SurfaceInfo(Gx2TileMode TileMode, int Pitch, int Height, int Depth, long Size) {
    internal uint Alignment { get; init; } = 1;
  }

  /// <summary>Computes the padded layout of one mip level.</summary>
  /// <param name="tileMode">The surface's tile mode, as stored.</param>
  /// <param name="bitsPerElement">Bits per pixel, or per 4x4 block for block-compressed formats.</param>
  /// <param name="width">The level's width in elements.</param>
  /// <param name="height">The level's height in elements.</param>
  /// <param name="slices">Slices of the level: 1, the depth of a volume or 6 for a cube map.</param>
  /// <param name="mipLevel">The mip level, 0 for the base.</param>
  /// <param name="isVolume">Whether the slices are depth (3D texture).</param>
  /// <param name="isCube">Whether the slices are cube faces.</param>
  public static SurfaceInfo ComputeSurfaceInfo(Gx2TileMode tileMode, int bitsPerElement, int width, int height, int slices, int mipLevel, bool isVolume = false, bool isCube = false) {
    if (bitsPerElement is not (8 or 16 or 32 or 64 or 128))
      throw new ArgumentOutOfRangeException(nameof(bitsPerElement), bitsPerElement, "Element sizes of 8 to 128 bits are supported.");
    if (width <= 0 || height <= 0 || slices <= 0)
      throw new ArgumentOutOfRangeException(nameof(width), "Surface dimensions must be positive.");

    if (tileMode == Gx2TileMode.LinearSpecial)
      return new(tileMode, width, height, slices, (long)width * height * slices * bitsPerElement / 8);
    if (tileMode is < Gx2TileMode.LinearGeneral or > Gx2TileMode.Tiled3BThick)
      throw new InvalidDataException($"GX2 tile mode {(int)tileMode} is not defined.");

    var input = new _Input((uint)bitsPerElement, (uint)width, (uint)height, (uint)slices, (uint)mipLevel, isVolume, isCube);
    var padDims = isCube && mipLevel == 0 ? 2u : 0u;
    var mode = _MipLevelTileMode(tileMode, input.Bpp, input.MipLevel, input.Width, input.Height, input.Slices, false);
    return mode switch {
      Gx2TileMode.LinearGeneral or Gx2TileMode.LinearAligned => _LinearInfo(input, padDims, mode),
      Gx2TileMode.Tiled1DThin1 or Gx2TileMode.Tiled1DThick => _MicroTiledInfo(input, padDims, mode),
      _ => _MacroTiledInfo(input, padDims, mode, tileMode),
    };
  }

  /// <summary>The byte offset of an element in a tiled surface level.</summary>
  /// <param name="x">Column in elements.</param>
  /// <param name="y">Row in elements.</param>
  /// <param name="slice">Slice.</param>
  /// <param name="bitsPerElement">Bits per element.</param>
  /// <param name="pitch">The level's padded pitch in elements.</param>
  /// <param name="height">The level's height in elements.</param>
  /// <param name="slices">The level's slice count.</param>
  /// <param name="tileMode">The tile mode the level uses (see <see cref="SurfaceInfo.TileMode"/>).</param>
  /// <param name="swizzle">The surface's swizzle word; bit 8 selects the pipe, bits 9-10 the bank.</param>
  public static long ComputeAddress(int x, int y, int slice, int bitsPerElement, int pitch, int height, int slices, Gx2TileMode tileMode, uint swizzle) {
    var bpp = (uint)bitsPerElement;
    return tileMode switch {
      Gx2TileMode.LinearGeneral or Gx2TileMode.LinearAligned or Gx2TileMode.LinearSpecial
        => ((long)(uint)pitch * (uint)height * (uint)slice + (long)(uint)y * (uint)pitch + (uint)x) * bpp / 8,
      Gx2TileMode.Tiled1DThin1 or Gx2TileMode.Tiled1DThick
        => _MicroTiledAddress((uint)x, (uint)y, (uint)slice, bpp, (uint)pitch, (uint)height, tileMode),
      _ => _MacroTiledAddress((uint)x, (uint)y, (uint)slice, bpp, (uint)pitch, (uint)height, tileMode, (swizzle >> 8) & 1, (swizzle >> 9) & 3),
    };
  }

  /// <summary>Copies a tiled surface level into linear rows of elements.</summary>
  /// <param name="tiled">The level's data.</param>
  /// <param name="linear">Receives <paramref name="width"/> x <paramref name="height"/> x <paramref name="slices"/> elements, slice-major.</param>
  /// <param name="width">Elements per row to copy.</param>
  /// <param name="height">Rows to copy.</param>
  /// <param name="slices">Slices to copy.</param>
  /// <param name="info">The level's layout from <see cref="ComputeSurfaceInfo"/>.</param>
  /// <param name="bitsPerElement">Bits per element.</param>
  /// <param name="swizzle">The surface's swizzle word.</param>
  public static void Untile(ReadOnlySpan<byte> tiled, Span<byte> linear, int width, int height, int slices, SurfaceInfo info, int bitsPerElement, uint swizzle)
    => _Copy(tiled, linear, width, height, slices, info, bitsPerElement, swizzle, false);

  /// <summary>Copies linear rows of elements into a tiled surface level, the inverse of <see cref="Untile"/>.</summary>
  public static void Tile(ReadOnlySpan<byte> linear, Span<byte> tiled, int width, int height, int slices, SurfaceInfo info, int bitsPerElement, uint swizzle)
    => _Copy(linear, tiled, width, height, slices, info, bitsPerElement, swizzle, true);

  private static void _Copy(ReadOnlySpan<byte> source, Span<byte> target, int width, int height, int slices, SurfaceInfo info, int bitsPerElement, uint swizzle, bool toTiled) {
    var bytes = bitsPerElement / 8;
    var tiledSpan = toTiled ? target.Length : source.Length;
    var linearSpan = toTiled ? source.Length : target.Length;
    if ((long)width * height * slices * bytes > linearSpan)
      throw new ArgumentException("The linear buffer is too small for the surface.");

    for (var z = 0; z < slices; ++z)
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var address = ComputeAddress(x, y, z, bitsPerElement, info.Pitch, info.Height, info.Depth, info.TileMode, swizzle);
      if (address + bytes > tiledSpan)
        throw new InvalidDataException($"GX2 surface data ends before element ({x}, {y}, {z}) at byte {address}.");

      var linear = (((long)z * height + y) * width + x) * bytes;
      if (toTiled)
        source.Slice((int)linear, bytes).CopyTo(target[(int)address..]);
      else
        source.Slice((int)address, bytes).CopyTo(target[(int)linear..]);
    }
  }

  private readonly record struct _Input(uint Bpp, uint Width, uint Height, uint Slices, uint MipLevel, bool IsVolume, bool IsCube);

  private static uint _BitsToBytes(uint bits) => (bits + 7) / 8;

  private static uint _Bit(uint value, int bit) => (value >> bit) & 1;

  private static uint _NextPow2(uint value) => value <= 1 ? 1 : BitOperations.RoundUpToPowerOf2(value);

  private static uint _AlignUp(uint value, uint alignment) => (value + alignment - 1) / alignment * alignment;

  private static uint _Thickness(Gx2TileMode mode) => mode switch {
    Gx2TileMode.Tiled1DThick or Gx2TileMode.Tiled2DThick or Gx2TileMode.Tiled2BThick
      or Gx2TileMode.Tiled3DThick or Gx2TileMode.Tiled3BThick => 4,
    _ => 1,
  };

  private static bool _IsThickMacroTiled(Gx2TileMode mode)
    => mode is Gx2TileMode.Tiled2DThick or Gx2TileMode.Tiled2BThick or Gx2TileMode.Tiled3DThick or Gx2TileMode.Tiled3BThick;

  private static bool _IsBankSwapped(Gx2TileMode mode)
    => mode is Gx2TileMode.Tiled2BThin1 or Gx2TileMode.Tiled2BThin2 or Gx2TileMode.Tiled2BThin4
      or Gx2TileMode.Tiled2BThick or Gx2TileMode.Tiled3BThin1 or Gx2TileMode.Tiled3BThick;

  private static Gx2TileMode _NonBankSwapped(Gx2TileMode mode) => mode switch {
    Gx2TileMode.Tiled2BThin1 => Gx2TileMode.Tiled2DThin1,
    Gx2TileMode.Tiled2BThin2 => Gx2TileMode.Tiled2DThin2,
    Gx2TileMode.Tiled2BThin4 => Gx2TileMode.Tiled2DThin4,
    Gx2TileMode.Tiled2BThick => Gx2TileMode.Tiled2DThick,
    Gx2TileMode.Tiled3BThin1 => Gx2TileMode.Tiled3DThin1,
    Gx2TileMode.Tiled3BThick => Gx2TileMode.Tiled3DThick,
    _ => mode,
  };

  private static uint _MacroTileAspectRatio(Gx2TileMode mode) => mode switch {
    Gx2TileMode.Tiled2DThin2 or Gx2TileMode.Tiled2BThin2 => 2,
    Gx2TileMode.Tiled2DThin4 or Gx2TileMode.Tiled2BThin4 => 4,
    _ => 1,
  };

  private static uint _Rotation(Gx2TileMode mode) => mode switch {
    Gx2TileMode.Tiled2DThin1 or Gx2TileMode.Tiled2DThin2 or Gx2TileMode.Tiled2DThin4 or Gx2TileMode.Tiled2DThick
      or Gx2TileMode.Tiled2BThin1 or Gx2TileMode.Tiled2BThin2 or Gx2TileMode.Tiled2BThin4 or Gx2TileMode.Tiled2BThick
      => _Pipes * ((_Banks >> 1) - 1),
    Gx2TileMode.Tiled3DThin1 or Gx2TileMode.Tiled3DThick or Gx2TileMode.Tiled3BThin1 or Gx2TileMode.Tiled3BThick
      => _Pipes >= 4 ? (_Pipes >> 1) - 1 : 1,
    _ => 0,
  };

  private static uint _TileSlices(Gx2TileMode mode, uint bpp) {
    var samples = _Thickness(mode) > 1 ? 4u : 1u;
    var bytesPerSample = _BitsToBytes(bpp * 64);
    var samplesPerTile = _SplitSize / bytesPerSample;
    return samplesPerTile != 0 ? Math.Max(1, samples / samplesPerTile) : 1;
  }

  private static Gx2TileMode _DegradeThickTileMode(Gx2TileMode mode, uint tileSlices) => mode switch {
    Gx2TileMode.Tiled2DThin2 when 2 * _PipeInterleaveBytes > _SplitSize => Gx2TileMode.Tiled2DThin1,
    Gx2TileMode.Tiled2DThin4 when 4 * _PipeInterleaveBytes > _SplitSize => Gx2TileMode.Tiled2DThin2,
    Gx2TileMode.Tiled2DThick when tileSlices > 1 => Gx2TileMode.Tiled2DThin1,
    Gx2TileMode.Tiled2BThin2 when 2 * _PipeInterleaveBytes > _SplitSize => Gx2TileMode.Tiled2BThin1,
    Gx2TileMode.Tiled2BThin4 when 4 * _PipeInterleaveBytes > _SplitSize => Gx2TileMode.Tiled2BThin2,
    Gx2TileMode.Tiled2BThick when tileSlices > 1 => Gx2TileMode.Tiled2BThin1,
    Gx2TileMode.Tiled3DThick when tileSlices > 1 => Gx2TileMode.Tiled3DThin1,
    Gx2TileMode.Tiled3BThick when tileSlices > 1 => Gx2TileMode.Tiled3BThin1,
    _ => mode,
  };

  private static Gx2TileMode _MipLevelTileMode(Gx2TileMode baseMode, uint bpp, uint level, uint width, uint height, uint slices, bool noRecursion) {
    var mode = _DegradeThickTileMode(baseMode, _TileSlices(baseMode, bpp));
    if (_Rotation(mode) % _Pipes == 0)
      mode = mode switch {
        Gx2TileMode.Tiled3DThin1 => Gx2TileMode.Tiled2DThin1,
        Gx2TileMode.Tiled3DThick => Gx2TileMode.Tiled2DThick,
        Gx2TileMode.Tiled3BThin1 => Gx2TileMode.Tiled2BThin1,
        Gx2TileMode.Tiled3BThick => Gx2TileMode.Tiled2BThick,
        _ => mode,
      };

    if (noRecursion || level == 0)
      return mode;

    if (bpp is 96 or 48 or 24)
      bpp /= 3;

    width = _NextPow2(width);
    height = _NextPow2(height);
    slices = _NextPow2(slices);

    mode = _NonBankSwapped(mode);
    var microTileBytes = _BitsToBytes(bpp * _Thickness(mode) * 64);
    var widthAlignFactor = microTileBytes <= _PipeInterleaveBytes ? _PipeInterleaveBytes / microTileBytes : 1u;
    var macroTileWidth = 8u * _Banks;
    var macroTileHeight = 8u * _Pipes;

    // Levels smaller than a macro tile fall back from 2D/3D to 1D tiling.
    switch (mode) {
      case Gx2TileMode.Tiled2DThin1 or Gx2TileMode.Tiled3DThin1:
        if (width < widthAlignFactor * macroTileWidth || height < macroTileHeight)
          mode = Gx2TileMode.Tiled1DThin1;
        break;
      case Gx2TileMode.Tiled2DThin2:
        macroTileWidth >>= 1;
        macroTileHeight *= 2;
        if (width < widthAlignFactor * macroTileWidth || height < macroTileHeight)
          mode = Gx2TileMode.Tiled1DThin1;
        break;
      case Gx2TileMode.Tiled2DThin4:
        macroTileWidth >>= 2;
        macroTileHeight *= 4;
        if (width < widthAlignFactor * macroTileWidth || height < macroTileHeight)
          mode = Gx2TileMode.Tiled1DThin1;
        break;
      case Gx2TileMode.Tiled2DThick or Gx2TileMode.Tiled3DThick:
        if (width < widthAlignFactor * macroTileWidth || height < macroTileHeight)
          mode = Gx2TileMode.Tiled1DThick;
        break;
    }

    if (slices < 4)
      mode = mode switch {
        Gx2TileMode.Tiled1DThick => Gx2TileMode.Tiled1DThin1,
        Gx2TileMode.Tiled2DThick => Gx2TileMode.Tiled2DThin1,
        Gx2TileMode.Tiled3DThick => Gx2TileMode.Tiled3DThin1,
        _ => mode,
      };

    return _MipLevelTileMode(mode, bpp, level, width, height, slices, true);
  }

  private static void _PadDimensions(Gx2TileMode mode, bool isCube, uint padDims, ref uint pitch, uint pitchAlign, ref uint height, uint heightAlign, ref uint slices, uint sliceAlign) {
    var thickness = _Thickness(mode);
    if (padDims == 0)
      padDims = 3;

    pitch = _AlignUp(pitch, pitchAlign);
    if (padDims > 1)
      height = _AlignUp(height, heightAlign);

    if (padDims > 2 || thickness > 1) {
      if (isCube)
        slices = _NextPow2(slices);
      if (thickness > 1)
        slices = _AlignUp(slices, sliceAlign);
    }
  }

  private static (uint Pitch, uint Height, uint Slices, uint PadDims) _MipPadding(_Input input, uint padDims) {
    uint pitch = input.Width, height = input.Height, slices = input.Slices;
    if (input.MipLevel != 0) {
      pitch = _NextPow2(pitch);
      height = _NextPow2(height);
      if (input.IsCube)
        padDims = slices <= 1 ? 2u : 0u;
      else
        slices = _NextPow2(slices);
    }

    return (pitch, height, slices, padDims);
  }

  private static SurfaceInfo _LinearInfo(_Input input, uint padDims, Gx2TileMode mode) {
    var pitchAlign = mode == Gx2TileMode.LinearAligned ? Math.Max(64u, 8u * _PipeInterleaveBytes / input.Bpp) : 1u;
    var (pitch, height, slices, pad) = _MipPadding(input, padDims);
    var thickness = _Thickness(mode);
    _PadDimensions(mode, input.IsCube, pad, ref pitch, pitchAlign, ref height, 1, ref slices, thickness);
    var size = ((long)height * pitch * (slices / thickness) * input.Bpp + 7) / 8;
    return new(mode, (int)pitch, (int)height, (int)slices, size) {
      Alignment = mode == Gx2TileMode.LinearAligned ? _PipeInterleaveBytes : 1u,
    };
  }

  private static SurfaceInfo _MicroTiledInfo(_Input input, uint padDims, Gx2TileMode mode) {
    var (pitch, height, slices, pad) = _MipPadding(input, padDims);
    if (input.MipLevel != 0 && mode == Gx2TileMode.Tiled1DThick && slices < 4)
      mode = Gx2TileMode.Tiled1DThin1;

    var thickness = _Thickness(mode);
    var bpp = input.Bpp is 96 or 48 or 24 ? input.Bpp / 3 : input.Bpp;
    var pitchAlign = Math.Max(8u, _PipeInterleaveBytes / bpp / thickness);
    _PadDimensions(mode, input.IsCube, pad, ref pitch, pitchAlign, ref height, 8, ref slices, thickness);
    var size = ((long)height * pitch * slices * input.Bpp + 7) / 8;
    return new(mode, (int)pitch, (int)height, (int)slices, size) { Alignment = _PipeInterleaveBytes };
  }

  private static (uint PitchAlign, uint HeightAlign, uint MacroWidth, uint MacroHeight) _MacroTiledAlignments(Gx2TileMode mode, uint bpp) {
    var aspectRatio = _MacroTileAspectRatio(mode);
    var thickness = _Thickness(mode);
    if (bpp is 96 or 48 or 24)
      bpp /= 3;
    if (bpp == 3)
      bpp = 1;

    var macroTileWidth = 8 * _Banks / aspectRatio;
    var macroTileHeight = aspectRatio * 8 * _Pipes;
    var pitchAlign = Math.Max(macroTileWidth, macroTileWidth * (_PipeInterleaveBytes / bpp / (8 * thickness)));
    return (pitchAlign, macroTileHeight, macroTileWidth, macroTileHeight);
  }

  private static uint _BankSwappedWidth(Gx2TileMode mode, uint bpp, uint pitch) {
    if (!_IsBankSwapped(mode))
      return 0;

    var bytesPerSample = 8 * bpp;
    var samplesPerTile = _SplitSize / bytesPerSample;
    var slicesPerTile = samplesPerTile != 0 ? Math.Max(1, 1 / samplesPerTile) : 1;
    var samples = _IsThickMacroTiled(mode) ? 4u : 1u;
    var bytesPerTileSlice = samples * bytesPerSample / slicesPerTile;

    var factor = _MacroTileAspectRatio(mode);
    var swapTiles = Math.Max(1, (_SwapSize >> 1) / bpp);
    var swapWidth = swapTiles * 8 * _Banks;
    var heightBytes = samples * factor * _Pipes * bpp / slicesPerTile;
    var swapMax = _Pipes * _Banks * _RowSize / heightBytes;
    var swapMin = _PipeInterleaveBytes * 8 * _Banks / bytesPerTileSlice;

    var width = Math.Min(swapMax, Math.Max(swapMin, swapWidth));
    while (width >= 2 * pitch)
      width >>= 1;

    return width;
  }

  private static SurfaceInfo _MacroTiledInfo(_Input input, uint padDims, Gx2TileMode mode, Gx2TileMode baseMode) {
    var (pitch, height, slices, pad) = _MipPadding(input, padDims);
    var bpp = input.Bpp;
    if (input.MipLevel != 0 && mode == Gx2TileMode.Tiled2DThick && slices < 4)
      mode = Gx2TileMode.Tiled2DThin1;

    if (mode != baseMode && input.MipLevel != 0 && _IsThickMacroTiled(baseMode) && !_IsThickMacroTiled(mode)) {
      var (baseAlign, baseHeightAlign, _, _) = _MacroTiledAlignments(baseMode, bpp);
      var pitchAlignFactor = Math.Max(1, (_PipeInterleaveBytes >> 3) / bpp);
      if (pitch < baseAlign * pitchAlignFactor || height < baseHeightAlign)
        return _MicroTiledInfo(input, pad, Gx2TileMode.Tiled1DThin1);
    }

    var (pitchAlign, heightAlign, macroWidth, macroHeight) = _MacroTiledAlignments(mode, bpp);
    var thickness = _Thickness(mode);
    var tileBytes = thickness == 1 ? bpp * macroWidth * macroHeight / 8 : _PipeInterleaveBytes;
    var splits = Math.Max(1, thickness * bpp * 8 / _SplitSize);
    var alignment = Math.Max(tileBytes, heightAlign * pitchAlign * bpp * thickness / 8) / splits;
    pitchAlign = Math.Max(pitchAlign, _BankSwappedWidth(mode, bpp, pitch));

    // No dual pitch alignment here: the R600 addrlib (and wiiu_swizzle) widen odd-macro-tile pitches,
    // the Wii U's own (Cemu's LatteAddrLib) does not, and the pitches stored in GX2 files agree with it.
    _PadDimensions(mode, input.IsCube, pad, ref pitch, pitchAlign, ref height, heightAlign, ref slices, thickness);
    var size = ((long)height * pitch * slices * bpp + 7) / 8;
    return new(mode, (int)pitch, (int)height, (int)slices, size) { Alignment = alignment };
  }

  private static uint _PixelIndexWithinMicroTile(uint x, uint y, uint z, uint bpp, Gx2TileMode mode) {
    uint x0 = _Bit(x, 0), x1 = _Bit(x, 1), x2 = _Bit(x, 2);
    uint y0 = _Bit(y, 0), y1 = _Bit(y, 1), y2 = _Bit(y, 2);
    uint b0, b1, b2, b3, b4, b5, b6 = 0, b7 = 0;

    // Displayable tiling: the order within an 8x8 micro tile depends on the element size.
    switch (bpp) {
      case 8: (b0, b1, b2, b3, b4, b5) = (x0, x1, x2, y1, y0, y2); break;
      case 16: (b0, b1, b2, b3, b4, b5) = (x0, x1, x2, y0, y1, y2); break;
      case 64: (b0, b1, b2, b3, b4, b5) = (x0, y0, x1, x2, y1, y2); break;
      case 128: (b0, b1, b2, b3, b4, b5) = (y0, x0, x1, x2, y1, y2); break;
      default: (b0, b1, b2, b3, b4, b5) = (x0, x1, y0, x2, y1, y2); break;
    }

    if (_Thickness(mode) > 1) {
      b6 = _Bit(z, 0);
      b7 = _Bit(z, 1);
    }

    return b0 | (b1 << 1) | (b2 << 2) | (b3 << 3) | (b4 << 4) | (b5 << 5) | (b6 << 6) | (b7 << 7);
  }

  private static long _MicroTiledAddress(uint x, uint y, uint slice, uint bpp, uint pitch, uint height, Gx2TileMode mode) {
    var thickness = mode == Gx2TileMode.Tiled1DThick ? 4u : 1u;
    var microTileBytes = (long)_BitsToBytes(_MicroTilePixels * thickness * bpp);
    var microTilesPerRow = pitch / _MicroTileWidth;
    var microTileOffset = microTileBytes * (x / _MicroTileWidth + (long)(y / _MicroTileHeight) * microTilesPerRow);
    var sliceBytes = (long)pitch * height * thickness * bpp / 8;
    var sliceOffset = slice / thickness * sliceBytes;
    var pixelOffset = bpp * _PixelIndexWithinMicroTile(x, y, slice, bpp, mode) / 8;
    return pixelOffset + microTileOffset + sliceOffset;
  }

  private static uint _PipeFromCoord(uint x, uint y) => _Bit(y, 3) ^ _Bit(x, 3);

  private static uint _BankFromCoord(uint x, uint y) {
    var ty = y / _Pipes;
    var bit0 = _Bit(ty, 4) ^ _Bit(x, 3);
    var bit1 = _Bit(ty, 3) ^ _Bit(x, 4);
    return bit0 | (bit1 << 1);
  }

  private static long _MacroTiledAddress(uint x, uint y, uint slice, uint bpp, uint pitch, uint height, Gx2TileMode mode, uint pipeSwizzle, uint bankSwizzle) {
    const int groupBits = 8; // log2(_PipeInterleaveBytes)
    const int pipeBits = 1;  // log2(_Pipes)
    const int bankBits = 2;  // log2(_Banks)

    var thickness = _Thickness(mode);
    var elementOffset = (long)(bpp * _PixelIndexWithinMicroTile(x, y, slice, bpp, mode)) / 8;

    var pipe = _PipeFromCoord(x, y);
    var bank = _BankFromCoord(x, y);
    var bankPipe = pipe + _Pipes * bank;
    var swizzle = pipeSwizzle + _Pipes * bankSwizzle;
    var sliceIn = _IsThickMacroTiled(mode) ? slice / _ThickTileThickness : slice;
    bankPipe ^= swizzle + sliceIn * _Rotation(mode);
    bankPipe %= _Pipes * _Banks;
    pipe = bankPipe % _Pipes;
    bank = bankPipe / _Pipes;

    var sliceBytes = ((long)pitch * height * thickness * bpp + 7) / 8;
    var sliceOffset = sliceBytes * (slice / thickness);

    var macroTilePitch = 8u * _Banks;
    var macroTileHeight = 8u * _Pipes;
    switch (mode) {
      case Gx2TileMode.Tiled2DThin2 or Gx2TileMode.Tiled2BThin2:
        macroTilePitch /= 2;
        macroTileHeight *= 2;
        break;
      case Gx2TileMode.Tiled2DThin4 or Gx2TileMode.Tiled2BThin4:
        macroTilePitch /= 4;
        macroTileHeight *= 4;
        break;
    }

    var macroTilesPerRow = pitch / macroTilePitch;
    var macroTileBytes = (long)_BitsToBytes(thickness * bpp * macroTileHeight * macroTilePitch);
    var macroTileX = x / macroTilePitch;
    var macroTileY = y / macroTileHeight;
    var macroTileOffset = macroTileBytes * (macroTileX + (long)macroTilesPerRow * macroTileY);

    if (_IsBankSwapped(mode)) {
      var swapIndex = macroTilePitch * macroTileX / _BankSwappedWidth(mode, bpp, pitch);
      bank ^= (uint)_BankSwapOrder[swapIndex & (_Banks - 1)];
    }

    const long groupMask = (1 << groupBits) - 1;
    var totalOffset = elementOffset + ((macroTileOffset + sliceOffset) >> (bankBits + pipeBits));
    var offsetHigh = (totalOffset & ~groupMask) << (bankBits + pipeBits);
    var offsetLow = totalOffset & groupMask;
    return ((long)bank << (pipeBits + groupBits)) | ((long)pipe << groupBits) | offsetLow | offsetHigh;
  }
}
