using System;

namespace FileFormat.Jpeg;

/// <summary>Per-component 2D array of coefficient blocks.</summary>
/// <remarks>
/// The coefficients of all blocks sit in one array, 64 to a block in raster order of blocks. They
/// used to be an object a block, each with an array of its own, which for a 24-megapixel photograph
/// is over a million objects and a hundred megabytes that all live until the decode ends. Allocating
/// them took as long as entropy-decoding the file, and because they all survived, every collection
/// while they were being made walked the lot — so decoders on several threads queued behind the
/// collector instead of running side by side. One array is a single allocation the collector does
/// not look into.
/// <para>
/// A component decoded at an eighth uses nothing of a block but its DC coefficient, so it keeps one
/// coefficient a block instead of 64. For a 24-megapixel photograph that is 750 KB of luma instead
/// of 48 MB, which a thumbnail of it used to allocate, fill and drop.
/// </para>
/// </remarks>
internal sealed class JpegComponentData {
  public int WidthInBlocks { get; init; }
  public int HeightInBlocks { get; init; }

  /// <summary>64, or 1 for a component of which only the DC coefficient is kept.</summary>
  public int CoefficientsPerBlock { get; init; } = 64;

  /// <summary>Every block's coefficients, block (x, y) at <c>(y * WidthInBlocks + x) * CoefficientsPerBlock</c>.</summary>
  public short[] Coefficients { get; init; } = [];

  /// <summary>The blocks as rows of blocks, so <c>Blocks[y][x]</c> reads as it always did.</summary>
  public BlockRows Blocks => new(this);

  public static JpegComponentData Allocate(int widthInBlocks, int heightInBlocks, bool dcOnly = false) {
    var perBlock = dcOnly ? 1 : 64;
    return new() {
      WidthInBlocks = widthInBlocks,
      HeightInBlocks = heightInBlocks,
      CoefficientsPerBlock = perBlock,
      Coefficients = new short[checked(widthInBlocks * heightInBlocks * perBlock)]
    };
  }

  /// <summary>Indexes rows of blocks.</summary>
  internal readonly struct BlockRows(JpegComponentData owner) {
    public BlockRow this[int y] => new(owner, y);
    public int Length => owner.HeightInBlocks;
  }

  /// <summary>Indexes the blocks of one row.</summary>
  internal readonly struct BlockRow(JpegComponentData owner, int y) {
    public JpegCoefficientBlock this[int x] {
      get {
        if ((uint)x >= (uint)owner.WidthInBlocks || (uint)y >= (uint)owner.HeightInBlocks)
          throw new IndexOutOfRangeException();

        var perBlock = owner.CoefficientsPerBlock;
        return new(owner.Coefficients, (y * owner.WidthInBlocks + x) * perBlock, perBlock);
      }
    }

    public int Length => owner.WidthInBlocks;
  }
}
