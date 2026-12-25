using System;

namespace FileFormat.Codecs.ConsoleTextures;

/// <summary>
/// The memory orders console GPUs keep texels in, as storage-index functions that one generic
/// reorder pass turns into rows.
/// </summary>
/// <remarks>
/// Each order is written as "where in storage does element (x, y) live", because that direction
/// needs no inverse: the decoder walks the picture in rows and reads from the computed index, and
/// the encoder walks it the same way and writes there. An element is a texel for plain formats and
/// a 4×4 block for block-compressed ones; the caller decides which.
/// <para/>
/// Sources, per order (the ladder rung is named where the order is defined below):
/// PSP GE blocks — PuyoTools (MIT) and Scarlet (MIT), which agree;
/// PS Vita swizzle — Scarlet's Morton decoder (MIT), checked against a real GXT file;
/// PS Vita tiles — derived from Vita3K's tiled-texture loader (GPL-2.0, read for its layout only);
/// RSX swizzle — the PS3 order as GtfDdsSharp implements it (read for its layout only);
/// GCN micro and macro tiles — AMD addrlib <c>ComputePixelIndexWithinMicroTile</c> and the micro- and
/// macro-tiled address computations (MIT);
/// Tegra X1 block linear — tegra_swizzle (MIT), whose GOB address functions come from Ryujinx (MIT).
/// </remarks>
internal static class TextureSwizzle {

  /// <summary>A storage-index function: the index of element (x, y) in the stored buffer.</summary>
  public delegate int StorageIndex(int x, int y);

  /// <summary>Copies a stored element buffer into row order.</summary>
  /// <param name="stored">The buffer as the hardware lays it out.</param>
  /// <param name="rows">Receives <paramref name="width"/> × <paramref name="height"/> elements in row order.</param>
  /// <param name="width">Elements per row to produce.</param>
  /// <param name="height">Rows to produce.</param>
  /// <param name="elementSize">Bytes per element.</param>
  /// <param name="indexOf">Where element (x, y) lives in <paramref name="stored"/>.</param>
  /// <exception cref="ArgumentException">An index falls outside <paramref name="stored"/>.</exception>
  public static void ToRows(ReadOnlySpan<byte> stored, Span<byte> rows, int width, int height, int elementSize, StorageIndex indexOf) {
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var from = (long)indexOf(x, y) * elementSize;
      if (from < 0 || from + elementSize > stored.Length)
        throw new ArgumentException($"Element ({x}, {y}) lies outside the stored texture data.", nameof(stored));

      stored.Slice((int)from, elementSize).CopyTo(rows.Slice((y * width + x) * elementSize, elementSize));
    }
  }

  /// <summary>Copies a row-ordered element buffer into the stored layout; the inverse of <see cref="ToRows"/>.</summary>
  public static void FromRows(ReadOnlySpan<byte> rows, Span<byte> stored, int width, int height, int elementSize, StorageIndex indexOf) {
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var to = (long)indexOf(x, y) * elementSize;
      if (to < 0 || to + elementSize > stored.Length)
        throw new ArgumentException($"Element ({x}, {y}) lies outside the stored texture buffer.", nameof(stored));

      rows.Slice((y * width + x) * elementSize, elementSize).CopyTo(stored.Slice((int)to, elementSize));
    }
  }

  #region PSP

  /// <summary>Bytes per row of one PSP GE swizzle block.</summary>
  public const int PspBlockStride = 16;

  /// <summary>Rows per PSP GE swizzle block.</summary>
  public const int PspBlockRows = 8;

  /// <summary>
  /// The storage offset of byte column <paramref name="column"/> of row <paramref name="row"/> in a
  /// PSP GE swizzled surface: 16-byte × 8-row blocks, blocks in rows, bytes in rows inside a block.
  /// </summary>
  /// <remarks>
  /// The order works on bytes rather than texels, so a block is 32 texels wide at 4 bits, 16 at 8,
  /// 8 at 16 and 4 at 32. <paramref name="stride"/> must be a multiple of 16.
  /// </remarks>
  public static int PspByteOffset(int column, int row, int stride) {
    var blocksPerRow = stride / PspBlockStride;
    var block = column / PspBlockStride + row / PspBlockRows * blocksPerRow;
    return block * PspBlockStride * PspBlockRows + row % PspBlockRows * PspBlockStride + column % PspBlockStride;
  }

  /// <summary>Undoes the PSP GE swizzle of a surface <paramref name="stride"/> bytes wide and <paramref name="rows"/> rows high.</summary>
  public static void PspUnswizzle(ReadOnlySpan<byte> stored, Span<byte> linear, int stride, int rows) {
    _CheckPspGeometry(stored.Length, linear.Length, stride, rows);
    for (var y = 0; y < rows; ++y)
    for (var x = 0; x < stride; x += PspBlockStride)
      stored.Slice(PspByteOffset(x, y, stride), PspBlockStride).CopyTo(linear.Slice(y * stride + x, PspBlockStride));
  }

  /// <summary>Applies the PSP GE swizzle; the inverse of <see cref="PspUnswizzle"/>.</summary>
  public static void PspSwizzle(ReadOnlySpan<byte> linear, Span<byte> stored, int stride, int rows) {
    _CheckPspGeometry(linear.Length, stored.Length, stride, rows);
    for (var y = 0; y < rows; ++y)
    for (var x = 0; x < stride; x += PspBlockStride)
      linear.Slice(y * stride + x, PspBlockStride).CopyTo(stored.Slice(PspByteOffset(x, y, stride), PspBlockStride));
  }

  private static void _CheckPspGeometry(int sourceLength, int targetLength, int stride, int rows) {
    if (stride <= 0 || stride % PspBlockStride != 0)
      throw new ArgumentException($"A PSP swizzled stride must be a positive multiple of {PspBlockStride} bytes, not {stride}.", nameof(stride));
    if (rows <= 0 || rows % PspBlockRows != 0)
      throw new ArgumentException($"A PSP swizzled surface must be a positive multiple of {PspBlockRows} rows high, not {rows}.", nameof(rows));

    var size = (long)stride * rows;
    if (sourceLength < size || targetLength < size)
      throw new ArgumentException("The buffers are smaller than the swizzled surface.");
  }

  #endregion

  #region Morton orders (PS Vita, PS3 RSX)

  /// <summary>
  /// The storage index of (x, y) in a PS Vita swizzled surface of power-of-two
  /// <paramref name="width"/> × <paramref name="height"/>.
  /// </summary>
  /// <remarks>
  /// Morton order inside squares of the smaller dimension, with x on the odd bits and y on the
  /// even ones; the squares follow one another along the longer dimension. Scarlet's decoder
  /// ("unswizzle logic by FireyFly") reads it this way, and a real 256×256 ARGB file decoded
  /// that way matches its source picture, where swapping the two bit roles does not.
  /// </remarks>
  public static int VitaSwizzledIndex(int x, int y, int width, int height)
    => _SquareMorton(even: y, odd: x, evenSize: height, oddSize: width);

  /// <summary>
  /// The storage index of (x, y) in a PS3 RSX swizzled surface of power-of-two
  /// <paramref name="width"/> × <paramref name="height"/>.
  /// </summary>
  /// <remarks>
  /// The bits of x and y alternate from the bottom, x first, while both still have bits; the
  /// leftover high bits of the longer dimension follow. That is the order GtfDdsSharp writes and
  /// reads, and it equals the square-Morton form with x on the even bits.
  /// </remarks>
  public static int RsxSwizzledIndex(int x, int y, int width, int height)
    => _SquareMorton(even: x, odd: y, evenSize: width, oddSize: height);

  private static int _SquareMorton(int even, int odd, int evenSize, int oddSize) {
    var side = Math.Min(evenSize, oddSize);
    var bits = Log2(side);
    var mask = side - 1;
    var low = _Spread(even & mask) | _Spread(odd & mask) << 1;
    var upper = evenSize > oddSize ? even >> bits : odd >> bits;
    return upper << (2 * bits) | low;
  }

  /// <summary>Spreads the low 16 bits of <paramref name="value"/> onto the even bit positions.</summary>
  private static int _Spread(int value) {
    var x = (uint)value & 0xFFFF;
    x = (x | x << 8) & 0x00FF00FF;
    x = (x | x << 4) & 0x0F0F0F0F;
    x = (x | x << 2) & 0x33333333;
    x = (x | x << 1) & 0x55555555;
    return (int)x;
  }

  /// <summary>The base-2 logarithm of a power of two.</summary>
  public static int Log2(int powerOfTwo) => 31 - int.LeadingZeroCount(powerOfTwo);

  /// <summary>The smallest power of two that is at least <paramref name="value"/>.</summary>
  public static int NextPowerOfTwo(int value) => value <= 1 ? 1 : 1 << (32 - int.LeadingZeroCount(value - 1));

  #endregion

  #region PS Vita tiles

  /// <summary>Edge of one PS Vita texture tile, in elements.</summary>
  public const int VitaTileSize = 32;

  /// <summary>
  /// The storage index of (x, y) in a PS Vita tiled surface: 32×32-element tiles in rows, each
  /// tile in rows inside.
  /// </summary>
  /// <remarks>Layout derived from Vita3K's tiled-texture loader; no real tiled file was available to confirm it.</remarks>
  public static int VitaTiledIndex(int x, int y, int width) {
    var tilesPerRow = (width + VitaTileSize - 1) / VitaTileSize;
    var tile = x / VitaTileSize + y / VitaTileSize * tilesPerRow;
    return tile * VitaTileSize * VitaTileSize + y % VitaTileSize * VitaTileSize + x % VitaTileSize;
  }

  #endregion

  #region AMD GCN micro tiles

  /// <summary>Edge of one GCN micro tile, in elements.</summary>
  public const int GcnMicroTileSize = 8;

  /// <summary>How the elements of one GCN micro tile are ordered.</summary>
  public enum GcnMicroTileType {
    /// <summary>Scan-out order; depends on the element size.</summary>
    Displayable,
    /// <summary>Plain Morton order (also used for depth sample order).</summary>
    NonDisplayable,
    /// <summary>Scan-out order turned 90°; depends on the element size.</summary>
    Rotated,
  }

  /// <summary>
  /// The index of element (x, y) inside its thin (one slice deep) 8×8 micro tile, converted from
  /// AMD addrlib's <c>ComputePixelIndexWithinMicroTile</c>.
  /// </summary>
  /// <param name="x">Element column; only the low three bits are used.</param>
  /// <param name="y">Element row; only the low three bits are used.</param>
  /// <param name="bitsPerElement">8, 16, 32, 64 or 128; a 4×4 compressed block counts as 64 or 128.</param>
  /// <param name="type">The micro tile mode.</param>
  public static int GcnThinMicroTileIndex(int x, int y, int bitsPerElement, GcnMicroTileType type) {
    int x0 = x & 1, x1 = x >> 1 & 1, x2 = x >> 2 & 1;
    int y0 = y & 1, y1 = y >> 1 & 1, y2 = y >> 2 & 1;
    ReadOnlySpan<int> bits = type switch {
      GcnMicroTileType.NonDisplayable => [x0, y0, x1, y1, x2, y2],
      GcnMicroTileType.Displayable => bitsPerElement switch {
        8 => [x0, x1, x2, y1, y0, y2],
        16 => [x0, x1, x2, y0, y1, y2],
        32 => [x0, x1, y0, x2, y1, y2],
        64 => [x0, y0, x1, x2, y1, y2],
        128 => [y0, x0, x1, x2, y1, y2],
        _ => throw new ArgumentOutOfRangeException(nameof(bitsPerElement), bitsPerElement, "GCN elements are 8 to 128 bits."),
      },
      GcnMicroTileType.Rotated => bitsPerElement switch {
        8 => [y0, y1, y2, x1, x0, x2],
        16 => [y0, y1, y2, x0, x1, x2],
        32 => [y0, y1, x0, y2, x1, x2],
        64 => [y0, x0, y1, x1, x2, y2],
        _ => throw new ArgumentOutOfRangeException(nameof(bitsPerElement), bitsPerElement, "Rotated GCN micro tiles hold 8 to 64-bit elements."),
      },
      _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    var index = 0;
    for (var i = 0; i < bits.Length; ++i)
      index |= bits[i] << i;
    return index;
  }

  /// <summary>
  /// The storage index of (x, y) in a GCN 1D-tiled thin surface: 8×8 micro tiles in rows of
  /// <paramref name="pitch"/> elements, ordered inside as <paramref name="type"/> says
  /// (addrlib <c>ComputeSurfaceAddrFromCoordMicroTiled</c>, one slice).
  /// </summary>
  public static int Gcn1DThinIndex(int x, int y, int pitch, int bitsPerElement, GcnMicroTileType type) {
    var tilesPerRow = pitch / GcnMicroTileSize;
    var tile = x / GcnMicroTileSize + y / GcnMicroTileSize * tilesPerRow;
    return tile * GcnMicroTileSize * GcnMicroTileSize + GcnThinMicroTileIndex(x, y, bitsPerElement, type);
  }

  /// <summary>
  /// The index of element (x, y, z) inside its 8×8×<paramref name="thickness"/> micro tile, converted
  /// from AMD addrlib's <c>ComputePixelIndexWithinMicroTile</c>: thin orders take the slice bits above
  /// the six in-tile bits, thick orders interleave them.
  /// </summary>
  /// <param name="x">Element column; only the low three bits are used.</param>
  /// <param name="y">Element row; only the low three bits are used.</param>
  /// <param name="z">Slice; only the low bits up to the thickness are used.</param>
  /// <param name="bitsPerElement">8, 16, 32, 64 or 128.</param>
  /// <param name="thickness">1, 4 or 8 slices per micro tile.</param>
  /// <param name="type">The micro tile mode; <see langword="null"/> for the thick order.</param>
  public static int GcnMicroTilePixelIndex(int x, int y, int z, int bitsPerElement, int thickness, GcnMicroTileType? type) {
    int z0 = z & 1, z1 = z >> 1 & 1, z2 = z >> 2 & 1;
    int index;
    if (type is { } thin) {
      index = GcnThinMicroTileIndex(x, y, bitsPerElement, thin);
      if (thickness > 1)
        index |= z0 << 6 | z1 << 7;
    } else {
      int x0 = x & 1, x1 = x >> 1 & 1, x2 = x >> 2 & 1;
      int y0 = y & 1, y1 = y >> 1 & 1, y2 = y >> 2 & 1;
      ReadOnlySpan<int> bits = bitsPerElement switch {
        8 or 16 => [x0, y0, x1, y1, z0, z1, x2, y2],
        32 => [x0, y0, x1, z0, y1, z1, x2, y2],
        64 or 128 => [x0, y0, z0, x1, y1, z1, x2, y2],
        _ => throw new ArgumentOutOfRangeException(nameof(bitsPerElement), bitsPerElement, "GCN elements are 8 to 128 bits."),
      };
      index = 0;
      for (var i = 0; i < bits.Length; ++i)
        index |= bits[i] << i;
    }

    if (thickness == 8)
      index |= z2 << 8;
    return index;
  }

  /// <summary>
  /// The byte offset of element (x, y, slice) in a GCN 1D-tiled (micro-tiled) surface, converted
  /// from addrlib's <c>ComputeSurfaceAddrFromCoordMicroTiled</c> for one sample.
  /// </summary>
  /// <param name="pitch">Elements per row, a multiple of 8.</param>
  /// <param name="height">Rows per slice, a multiple of 8.</param>
  public static long GcnMicroTiledOffset(int x, int y, int slice, int pitch, int height, int bitsPerElement, int thickness, GcnMicroTileType? type) {
    var microTileBytes = GcnMicroTileSize * GcnMicroTileSize * thickness * bitsPerElement / 8;
    var sliceBytes = (long)pitch * height * thickness * bitsPerElement / 8;
    var tile = (long)(y / GcnMicroTileSize) * (pitch / GcnMicroTileSize) + x / GcnMicroTileSize;
    var pixel = GcnMicroTilePixelIndex(x, y, slice, bitsPerElement, thickness, type);
    return slice / thickness * sliceBytes + tile * microTileBytes + pixel * bitsPerElement / 8;
  }

  /// <summary>The GCN pipe layouts addrlib knows for macro tiling (<c>ADDR_PIPECFG_*</c>), the ones a PS4 uses.</summary>
  public enum GcnPipeConfig {
    /// <summary>Two pipes.</summary>
    P2,
    /// <summary>Eight pipes, 32×32 / 8×16.</summary>
    P8_32x32_8x16,
    /// <summary>Eight pipes, 32×32 / 16×16.</summary>
    P8_32x32_16x16,
    /// <summary>Sixteen pipes, 32×32 / 8×16.</summary>
    P16_32x32_8x16,
  }

  /// <summary>How a GCN 2D (macro-tiled) surface rotates banks and pipes across slices (addrlib's tile-mode family).</summary>
  public enum GcnMacroRotation {
    /// <summary><c>2D_TILED</c>: banks rotate per slice.</summary>
    TwoD,
    /// <summary><c>3D_TILED</c>: pipes and banks rotate per slice.</summary>
    ThreeD,
    /// <summary><c>PRT_TILED</c>: partially resident, no rotation; addresses repeat per macro tile.</summary>
    Prt,
    /// <summary><c>PRT_2D_TILED</c>: partially resident with tile-split bank rotation only.</summary>
    Prt2D,
    /// <summary><c>PRT_3D_TILED</c>: partially resident with tile-split bank rotation only.</summary>
    Prt3D,
  }

  /// <summary>The bank and pipe parameters of one GCN macro-tiled surface (addrlib <c>ADDR_TILEINFO</c> plus the mode).</summary>
  public readonly record struct GcnMacroTileInfo(
    GcnPipeConfig PipeConfig, int Banks, int BankWidth, int BankHeight, int MacroAspect, int TileSplitBytes,
    GcnMacroRotation Rotation, int Thickness, GcnMicroTileType? MicroType) {

    /// <summary>Pipes the configuration spreads a macro tile over.</summary>
    public int Pipes => this.PipeConfig switch { GcnPipeConfig.P2 => 2, GcnPipeConfig.P16_32x32_8x16 => 16, _ => 8 };

    /// <summary>Macro tile width in elements.</summary>
    public int MacroTileWidth => GcnMicroTileSize * this.BankWidth * this.Pipes * this.MacroAspect;

    /// <summary>Macro tile height in elements.</summary>
    public int MacroTileHeight => GcnMicroTileSize * this.BankHeight * this.Banks / this.MacroAspect;
  }

  /// <summary>
  /// The byte offset of element (x, y, slice) in a GCN 2D-tiled (macro-tiled) surface, converted from
  /// addrlib's <c>ComputeSurfaceAddrFromCoordMacroTiled</c>, <c>ComputeBankFromCoord</c> and the SI/CI
  /// <c>ComputePipeFromCoord</c>, for one sample, no base swizzle, 256-byte pipe interleave and a bank
  /// interleave of one.
  /// </summary>
  /// <param name="pitch">Elements per row, a multiple of the macro tile width.</param>
  /// <param name="height">Rows per slice, a multiple of the macro tile height.</param>
  public static long GcnMacroTiledOffset(int x, int y, int slice, int pitch, int height, int bitsPerElement, in GcnMacroTileInfo info) {
    const int pipeInterleaveBits = 8;
    var thickness = info.Thickness;
    var pipes = info.Pipes;
    var pipeBits = Log2(pipes);
    var bankBits = Log2(info.Banks);

    var microTileBytes = GcnMicroTileSize * GcnMicroTileSize * thickness * bitsPerElement / 8;
    var elementOffset = (long)GcnMicroTilePixelIndex(x, y, slice, bitsPerElement, thickness, info.MicroType) * bitsPerElement / 8;

    var slicesPerTile = 1;
    var tileSplitSlice = 0;
    if (microTileBytes > info.TileSplitBytes && thickness == 1) {
      slicesPerTile = microTileBytes / info.TileSplitBytes;
      tileSplitSlice = (int)(elementOffset / info.TileSplitBytes);
      elementOffset %= info.TileSplitBytes;
      microTileBytes = info.TileSplitBytes;
    }

    var macroTilePitch = info.MacroTileWidth;
    var macroTileHeight = info.MacroTileHeight;
    var macroTileBytes = (long)microTileBytes * (macroTilePitch / GcnMicroTileSize) * (macroTileHeight / GcnMicroTileSize) / (pipes * info.Banks);
    var macroTilesPerRow = pitch / macroTilePitch;
    var macroTileOffset = ((long)(y / macroTileHeight) * macroTilesPerRow + x / macroTilePitch) * macroTileBytes;
    var sliceBytes = (long)macroTilesPerRow * (height / macroTileHeight) * macroTileBytes;
    var sliceOffset = sliceBytes * (tileSplitSlice + (long)slicesPerTile * (slice / thickness));

    var tileRow = y / GcnMicroTileSize % info.BankHeight;
    var tileColumn = x / GcnMicroTileSize / pipes % info.BankWidth;
    var tileOffset = (long)(tileRow * info.BankWidth + tileColumn) * microTileBytes;
    var total = sliceOffset + macroTileOffset + elementOffset + tileOffset;

    if (info.Rotation == GcnMacroRotation.Prt) {
      x %= macroTilePitch;
      y %= macroTileHeight;
    }

    var pipe = _GcnPipe(x, y, slice, info);
    var bank = _GcnBank(x, y, slice, tileSplitSlice, info);
    return (total & ((1 << pipeInterleaveBits) - 1))
      | (long)pipe << pipeInterleaveBits
      | (long)bank << (pipeInterleaveBits + pipeBits)
      | total >> pipeInterleaveBits << (pipeInterleaveBits + pipeBits + bankBits);
  }

  private static int _GcnPipe(int x, int y, int slice, in GcnMacroTileInfo info) {
    int tx = x / GcnMicroTileSize, ty = y / GcnMicroTileSize;
    int x3 = tx & 1, x4 = tx >> 1 & 1, x5 = tx >> 2 & 1, x6 = tx >> 3 & 1;
    int y3 = ty & 1, y4 = ty >> 1 & 1, y5 = ty >> 2 & 1, y6 = ty >> 3 & 1;
    var pipe = info.PipeConfig switch {
      GcnPipeConfig.P2 => x3 ^ y3,
      GcnPipeConfig.P8_32x32_8x16 => (x4 ^ y3 ^ x5) | (x3 ^ y4) << 1 | (x5 ^ y5) << 2,
      GcnPipeConfig.P8_32x32_16x16 => (x3 ^ y3 ^ x4) | (x4 ^ y4) << 1 | (x5 ^ y5) << 2,
      _ => (x4 ^ y3) | (x3 ^ y4) << 1 | (x5 ^ y6) << 2 | (x6 ^ y5) << 3,
    };

    var pipes = info.Pipes;
    var rotation = info.Rotation == GcnMacroRotation.ThreeD ? Math.Max(1, pipes / 2 - 1) * (slice / info.Thickness) : 0;
    return pipe ^ (rotation & (pipes - 1));
  }

  private static int _GcnBank(int x, int y, int slice, int tileSplitSlice, in GcnMacroTileInfo info) {
    var tx = x / GcnMicroTileSize / (info.BankWidth * info.Pipes);
    var ty = y / GcnMicroTileSize / info.BankHeight;
    int x3 = tx & 1, x4 = tx >> 1 & 1, x5 = tx >> 2 & 1, x6 = tx >> 3 & 1;
    int y3 = ty & 1, y4 = ty >> 1 & 1, y5 = ty >> 2 & 1, y6 = ty >> 3 & 1;
    var banks = info.Banks;
    var bank = banks switch {
      16 => (x3 ^ y6) | (x4 ^ y5 ^ y6) << 1 | (x5 ^ y4) << 2 | (x6 ^ y3) << 3,
      8 => (x3 ^ y5) | (x4 ^ y4 ^ y5) << 1 | (x5 ^ y3) << 2,
      4 => (x3 ^ y4) | (x4 ^ y3) << 1,
      2 => x3 ^ y3,
      _ => throw new ArgumentOutOfRangeException(nameof(info), banks, "GCN surfaces have 2, 4, 8 or 16 banks."),
    };

    // SiLib::HwlPreAdjustBank changes nothing for the pipe layouts listed here.
    var sliceRotation = info.Rotation switch {
      GcnMacroRotation.TwoD => (banks / 2 - 1) * (slice / info.Thickness),
      GcnMacroRotation.ThreeD => Math.Max(1, info.Pipes / 2 - 1) * (slice / info.Thickness) / info.Pipes,
      _ => 0,
    };
    var splitRotation = info.Thickness == 1 && info.Rotation is not GcnMacroRotation.Prt ? (banks / 2 + 1) * tileSplitSlice : 0;
    bank ^= sliceRotation;
    bank ^= splitRotation;
    return bank & (banks - 1);
  }

  #endregion

  #region Tegra X1 block linear

  /// <summary>Width of a Tegra GOB (group of bytes) in bytes.</summary>
  public const int TegraGobWidth = 64;

  /// <summary>Height of a Tegra GOB in rows.</summary>
  public const int TegraGobHeight = 8;

  /// <summary>Bytes in one Tegra GOB.</summary>
  public const int TegraGobSize = TegraGobWidth * TegraGobHeight;

  /// <summary>
  /// The default block height, in GOBs, of the first level of a surface <paramref name="height"/>
  /// elements high: the largest of 16, 8, 4, 2 GOBs that one and a half times the height reaches
  /// eight rows a GOB into, else one (tegra_swizzle <c>block_height_mip0</c>).
  /// </summary>
  public static int TegraBlockHeight(int height) {
    var heightAndHalf = height + height / 2;
    return heightAndHalf >= 128 ? 16 : heightAndHalf >= 64 ? 8 : heightAndHalf >= 32 ? 4 : heightAndHalf >= 16 ? 2 : 1;
  }

  /// <summary>
  /// The block height of a smaller level <paramref name="height"/> elements high: the first level's
  /// halved while half of it still covers the level (tegra_swizzle <c>mip_block_height</c>).
  /// </summary>
  public static int TegraMipBlockHeight(int height, int blockHeightMip0) {
    var blockHeight = blockHeightMip0;
    while (height <= blockHeight / 2 * TegraGobHeight && blockHeight > 1)
      blockHeight /= 2;

    return blockHeight;
  }

  /// <summary>Bytes one block-linear level takes: whole GOBs across, whole blocks down.</summary>
  public static long TegraBlockLinearSize(int width, int height, int bytesPerElement, int blockHeight) {
    var widthInGobs = ((long)width * bytesPerElement + TegraGobWidth - 1) / TegraGobWidth;
    var rowsPerBlock = (long)TegraGobHeight * blockHeight;
    var heightInBlocks = (height + rowsPerBlock - 1) / rowsPerBlock;
    return widthInGobs * heightInBlocks * blockHeight * TegraGobSize;
  }

  /// <summary>
  /// The storage index of element (x, y) of a 2D block-linear surface <paramref name="width"/>
  /// elements wide. Blocks are one GOB wide and <paramref name="blockHeight"/> GOBs high, laid out
  /// in rows; inside a GOB a byte at (x, y) sits at x₅ y₂ y₁ x₄ y₀ x₃x₂x₁x₀ (Tegra X1 TRM, as
  /// tegra_swizzle's <c>gob_offset</c>). Elements are 1 to 16 bytes, so each stays contiguous.
  /// <para/>
  /// The Switch 2 orders a GOB as x₅ y₂ x₄ y₁ y₀ x₃x₂x₁x₀ instead (Nintendo-File-Formats, NVN page);
  /// <paramref name="switch2"/> selects that order.
  /// </summary>
  public static int TegraBlockLinearIndex(int x, int y, int width, int bytesPerElement, int blockHeight, bool switch2 = false) {
    var byteX = x * bytesPerElement;
    var widthInGobs = (width * bytesPerElement + TegraGobWidth - 1) / TegraGobWidth;
    var blockBytes = TegraGobSize * blockHeight;
    var rowsPerBlock = TegraGobHeight * blockHeight;
    var address = y / rowsPerBlock * blockBytes * widthInGobs
      + y % rowsPerBlock / TegraGobHeight * TegraGobSize
      + byteX / TegraGobWidth * blockBytes
      + (switch2
        ? byteX % 64 / 32 * 256 + y % 8 / 4 * 128 + byteX % 32 / 16 * 64 + y % 4 * 16 + byteX % 16
        : byteX % 64 / 32 * 256 + y % 8 / 2 * 64 + byteX % 32 / 16 * 32 + y % 2 * 16 + byteX % 16);
    return address / bytesPerElement;
  }

  /// <summary>
  /// Rounds the size of one array layer up to whole blocks of GOBs, the block height shrunk as for a
  /// level <paramref name="height"/> elements high (tegra_swizzle <c>align_layer_size</c>, 2D).
  /// </summary>
  public static long TegraAlignLayerSize(long layerSize, int height, int blockHeightMip0) {
    var gobHeight = TegraMipBlockHeight(height, blockHeightMip0);
    long unit = gobHeight * TegraGobSize;
    return (layerSize + unit - 1) / unit * unit;
  }

  #endregion
}
