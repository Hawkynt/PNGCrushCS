using System;

namespace FileFormat.Avif.Codec;

/// <summary>What later blocks and the filters behind the reconstruction ask about a decoded block.</summary>
internal struct Av1BlockInfo {
  public ushort MiRow;
  public ushort MiCol;
  public byte Size;
  public byte YMode;
  public byte UvMode;

  /// <summary>RefFrame[ 0 ] and RefFrame[ 1 ]: -1 for none, 0 for intra.</summary>
  public sbyte RefFrame0;
  public sbyte RefFrame1;
  public byte SegmentId;

  /// <summary>interp_filter[ 0 ], applied down the columns, and interp_filter[ 1 ], along the rows.</summary>
  public byte InterpFilter0;
  public byte InterpFilter1;
  public byte PaletteSizeY;
  public byte PaletteSizeUv;
  public byte CompGroupIdx;
  public byte CompoundIdx;
  public bool Skip;

  /// <summary>Set for every motion compensated block, intra block copy included.</summary>
  public bool IsInter;
  public bool SkipMode;
  public sbyte DeltaLf0;
  public sbyte DeltaLf1;
  public sbyte DeltaLf2;
  public sbyte DeltaLf3;
  public Av1MotionVector Mv0;
  public Av1MotionVector Mv1;
  public ushort[]? PaletteColorsY;
  public ushort[]? PaletteColorsU;

  public readonly int DeltaLf(int index) => index switch {
    0 => this.DeltaLf0, 1 => this.DeltaLf1, 2 => this.DeltaLf2, _ => this.DeltaLf3,
  };

  public readonly int RefFrame(int list) => list == 0 ? this.RefFrame0 : this.RefFrame1;

  public readonly Av1MotionVector Mv(int list) => list == 0 ? this.Mv0 : this.Mv1;
}

/// <summary>A reference frame as the current frame sees it, with the scale factors of AV1 7.11.3.3.</summary>
internal sealed class Av1ScaledReference {

  private const int _REF_SCALE_SHIFT = 14;

  public Av1ScaledReference(Av1DecodedFrame picture, Av1FrameHeader current) {
    this.Picture = picture;
    this.XScale = ((picture.Width << _REF_SCALE_SHIFT) + current.FrameWidth / 2) / current.FrameWidth;
    this.YScale = ((picture.Height << _REF_SCALE_SHIFT) + current.FrameHeight / 2) / current.FrameHeight;
    this.IsValid = 2 * current.FrameWidth >= picture.Width && 2 * current.FrameHeight >= picture.Height
      && current.FrameWidth <= 16 * picture.Width && current.FrameHeight <= 16 * picture.Height;
  }

  public Av1DecodedFrame Picture { get; }
  public int XScale { get; }
  public int YScale { get; }

  /// <summary>Whether the sizes stay within what the format allows between two frames.</summary>
  public bool IsValid { get; }

  public bool IsScaled => this.XScale != 1 << _REF_SCALE_SHIFT || this.YScale != 1 << _REF_SCALE_SHIFT;
}

/// <summary>Everything the tiles of one frame write and the filters read afterwards.</summary>
internal sealed class Av1FrameState {

  private Av1BlockInfo[] _blocks;
  private int _blockCount = 1;

  public Av1FrameState(Av1SequenceHeader sequence, Av1FrameHeader header) {
    this.Sequence = sequence;
    this.Header = header;
    this.Picture = new(sequence, header.FrameWidth, header.FrameHeight);
    this.MiCols = this.Picture.MiCols;
    this.MiRows = this.Picture.MiRows;
    this.Grid = new int[this.MiCols * this.MiRows];
    this._blocks = new Av1BlockInfo[Math.Max(64, this.Grid.Length / 8)];
    this.TxSizes = new byte[this.Picture.NumPlanes][];
    for (var plane = 0; plane < this.TxSizes.Length; ++plane)
      this.TxSizes[plane] = new byte[this.Grid.Length];

    // One spare column and row, because a 128 wide superblock clears and sets two of them.
    this.CdefStride = ((this.MiCols + 15) >> 4) + 1;
    this.CdefIndices = new sbyte[this.CdefStride * (((this.MiRows + 15) >> 4) + 1)];
    Array.Fill(this.CdefIndices, (sbyte)-1);
    if (header.SegmentationEnabled)
      this.SegmentIds = new byte[this.Grid.Length];
    if (header.UsesLr)
      this.Restoration = new(header, this.Picture);
  }

  public Av1SequenceHeader Sequence { get; }
  public Av1FrameHeader Header { get; }
  public Av1DecodedFrame Picture { get; }
  public int MiCols { get; }
  public int MiRows { get; }

  /// <summary>For each 4x4 luma unit the index of the block covering it; zero while nothing has been
  /// decoded there.</summary>
  public int[] Grid { get; }

  /// <summary>Transform size of each 4x4 unit of a plane, in units of that plane but with the stride
  /// <see cref="MiCols"/>.</summary>
  public byte[][] TxSizes { get; }

  /// <summary>cdef_idx per 64x64 luma area, -1 where none was coded.</summary>
  public sbyte[] CdefIndices { get; }

  public int CdefStride { get; }

  /// <summary>Segment of each 4x4 unit, or <c>null</c> without segmentation.</summary>
  public byte[]? SegmentIds { get; }

  /// <summary>PrevSegmentIds of AV1 7.20, or <c>null</c> when all are zero.</summary>
  public byte[]? PreviousSegmentIds { get; init; }

  public Av1LoopRestorationUnits? Restoration { get; }

  /// <summary>The reference pictures by ref_frame; entry zero is unused.</summary>
  public Av1ScaledReference?[] References { get; } = new Av1ScaledReference?[Av1Constants.NumRefFrames];

  /// <summary>The projected motion field, or <c>null</c> when the frame does not use one.</summary>
  public Av1MotionField? MotionField { get; init; }

  /// <summary>The block covering a 4x4 unit. The reference stays valid until the next block is added.</summary>
  public ref Av1BlockInfo BlockAt(int miRow, int miCol) => ref this._blocks[this.Grid[miRow * this.MiCols + miCol]];

  public ref Av1BlockInfo Block(int index) => ref this._blocks[index];

  /// <summary>Adds a block and enters it for each 4x4 unit it covers inside the frame.</summary>
  public void Add(in Av1BlockInfo block) {
    if (this._blockCount == this._blocks.Length)
      Array.Resize(ref this._blocks, this._blocks.Length * 2);

    var index = this._blockCount++;
    this._blocks[index] = block;
    var width = Math.Min(Av1StructureTables.MiSizeWide[block.Size], this.MiCols - block.MiCol);
    var rowEnd = Math.Min(block.MiRow + Av1StructureTables.MiSizeHigh[block.Size], this.MiRows);
    for (int row = block.MiRow; row < rowEnd; ++row) {
      var start = row * this.MiCols + block.MiCol;
      this.Grid.AsSpan(start, width).Fill(index);
      this.SegmentIds?.AsSpan(start, width).Fill(block.SegmentId);
    }
  }
}
