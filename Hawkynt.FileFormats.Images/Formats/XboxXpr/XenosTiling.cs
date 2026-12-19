using System;

namespace FileFormat.XboxXpr;

/// <summary>The Xbox 360 GPU's (Xenos) 2D tiled texture layout: 32x32-block macro tiles, micro tiles and pipe/bank bits.</summary>
/// <remarks>
/// Converted from xenia's <c>src/xenia/gpu/texture_address.h</c> (<c>TiledCombine</c>,
/// <c>Tiled2D</c>; BSD-3-Clause, see THIRD-PARTY-NOTICE.XboxXpr.txt). A block is a texel, or a
/// 4x4 block of a compressed format. The pitch and the height are rounded up to 32 blocks.
/// </remarks>
internal static class XenosTiling {

  /// <summary>Pitch and height are stored rounded up to this many blocks.</summary>
  public const int ALIGNMENT = 32;

  public static int Align(int blocks) => (blocks + ALIGNMENT - 1) & ~(ALIGNMENT - 1);

  /// <summary>The byte offset of block (x, y) in a tiled level of the given aligned pitch (in blocks).</summary>
  public static int Tiled2D(int x, int y, int pitchAligned, int bytesPerBlockLog2) {
    var outerBlocks = ((y >> 5) * (pitchAligned >> 5) + (x >> 5)) << 6;
    var innerBlocks = (((y >> 1) & 0b111) << 3) | (x & 0b111);
    var outerInnerBytes = (outerBlocks | innerBlocks) << bytesPerBlockLog2;
    var bank = (y >> 4) & 0b1;
    var pipe = ((x >> 3) & 0b11) ^ (((y >> 3) & 0b1) << 1);
    return ((y & 1) << 4) | (pipe << 6) | (bank << 11)
      | (outerInnerBytes & 0b1111)
      | (((outerInnerBytes >> 4) & 0b1) << 5)
      | (((outerInnerBytes >> 5) & 0b111) << 8)
      | (outerInnerBytes >> 8 << 12);
  }

  /// <summary>Bytes a tiled level of this size spans: to the end of the furthest block of its 32x32-block macro tiles.</summary>
  /// <remarks>
  /// With fewer than four bytes a block, two or four consecutive macro tiles share their 4 KiB pages
  /// and the bank bit, so an odd count of macro tiles reaches past pitch × height × bytes.
  /// </remarks>
  public static long TiledSize(int pitchBlocks, int heightBlocks, int bytesPerBlock)
    => Extent(Align(pitchBlocks), Align(heightBlocks), Align(pitchBlocks), bytesPerBlock);

  /// <summary>
  /// The end of the furthest of the first <paramref name="widthBlocks"/> × <paramref name="heightBlocks"/>
  /// blocks. Addresses grow with the macro tile index from page to page and at most four consecutive
  /// macro tiles share a page, so only the last four macro tiles are searched.
  /// </summary>
  public static long Extent(int widthBlocks, int heightBlocks, int pitchBlocks, int bytesPerBlock) {
    var pitch = Align(pitchBlocks);
    var log2 = int.Log2(bytesPerBlock);
    var macrosAcross = pitch / ALIGNMENT;
    var last = (long)((heightBlocks - 1) / ALIGNMENT) * macrosAcross + (widthBlocks - 1) / ALIGNMENT;
    long end = 0;
    for (var macro = Math.Max(0, last - 3); macro <= last; ++macro) {
      var x0 = (int)(macro % macrosAcross) * ALIGNMENT;
      var y0 = (int)(macro / macrosAcross) * ALIGNMENT;
      for (var y = y0; y < Math.Min(y0 + ALIGNMENT, heightBlocks); ++y)
        for (var x = x0; x < Math.Min(x0 + ALIGNMENT, widthBlocks); ++x)
          end = Math.Max(end, Tiled2D(x, y, pitch, log2) + (long)bytesPerBlock);
    }

    return end;
  }

  /// <summary>Copies a tiled level into row-major blocks, <paramref name="widthBlocks"/> wide.</summary>
  public static byte[] Untile(ReadOnlySpan<byte> source, int widthBlocks, int heightBlocks, int pitchBlocks, int bytesPerBlock) {
    var log2 = int.Log2(bytesPerBlock);
    var pitchAligned = Align(pitchBlocks);
    var result = new byte[widthBlocks * heightBlocks * bytesPerBlock];
    for (var y = 0; y < heightBlocks; ++y)
      for (var x = 0; x < widthBlocks; ++x)
        source.Slice(Tiled2D(x, y, pitchAligned, log2), bytesPerBlock).CopyTo(result.AsSpan((y * widthBlocks + x) * bytesPerBlock));

    return result;
  }

  /// <summary>Lays row-major blocks out tiled, padded to whole macro tiles with zeros.</summary>
  public static byte[] Tile(ReadOnlySpan<byte> source, int widthBlocks, int heightBlocks, int bytesPerBlock) {
    var log2 = int.Log2(bytesPerBlock);
    var pitchAligned = Align(widthBlocks);
    var result = new byte[TiledSize(widthBlocks, heightBlocks, bytesPerBlock)];
    for (var y = 0; y < heightBlocks; ++y)
      for (var x = 0; x < widthBlocks; ++x)
        source.Slice((y * widthBlocks + x) * bytesPerBlock, bytesPerBlock).CopyTo(result.AsSpan(Tiled2D(x, y, pitchAligned, log2)));

    return result;
  }
}
