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
/// GCN micro tiles — AMD addrlib <c>ComputePixelIndexWithinMicroTile</c> (MIT).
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

  #endregion
}
