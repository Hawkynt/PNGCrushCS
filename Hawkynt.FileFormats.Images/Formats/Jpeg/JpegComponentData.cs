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
/// </remarks>
internal sealed class JpegComponentData {
  public int WidthInBlocks { get; init; }
  public int HeightInBlocks { get; init; }

  /// <summary>Every block's coefficients, block (x, y) at <c>(y * WidthInBlocks + x) * 64</c>.</summary>
  public short[] Coefficients { get; init; } = [];

  /// <summary>The blocks as rows of blocks, so <c>Blocks[y][x]</c> reads as it always did.</summary>
  public BlockRows Blocks => new(this);

  public static JpegComponentData Allocate(int widthInBlocks, int heightInBlocks)
    => new() {
      WidthInBlocks = widthInBlocks,
      HeightInBlocks = heightInBlocks,
      Coefficients = new short[checked(widthInBlocks * heightInBlocks * 64)]
    };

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

        return new(owner.Coefficients, (y * owner.WidthInBlocks + x) * 64);
      }
    }

    public int Length => owner.WidthInBlocks;
  }
}
