using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>The quantised coefficients of one component, 64 per block in transposed order.</summary>
/// <remarks>
/// A partition holds only the block rows it codes, starting at <see cref="Offset"/>; a block outside
/// what has been stored reads as zero, as in lepton_jpeg_rust's <c>BlockBasedImage</c>.
/// </remarks>
internal sealed class LeptonBlockImage {
  private static readonly short[] _Empty = new short[64];
  private readonly short[] _coefficients;
  private int _count;

  public int BlockWidth { get; }
  public int BlockHeight { get; }
  public int Offset { get; }
  public int Count => this._count;

  private LeptonBlockImage(int blockWidth, int blockHeight, int offset, short[] coefficients, int count) {
    this.BlockWidth = blockWidth;
    this.BlockHeight = blockHeight;
    this.Offset = offset;
    this._coefficients = coefficients;
    this._count = count;
  }

  /// <summary>Room for the blocks of luma rows [<paramref name="lumaStart"/>, <paramref name="lumaEnd"/>) in one component.</summary>
  public static LeptonBlockImage ForRows(LeptonJpegHeader header, int component, int lumaStart, int lumaEnd) {
    var info = header.Components[component];
    long size = info.BlockCount;
    long lumaRows = header.Components[0].BlockRows;
    var capacity = (size * (lumaEnd - lumaStart) + lumaRows - 1) / lumaRows;
    var offset = size * lumaStart / lumaRows;
    return new(info.BlockColumns, info.BlockRows, (int)offset, new short[checked(capacity * 64)], 0);
  }

  public ReadOnlySpan<short> Block(int position) {
    var relative = (uint)(position - this.Offset);
    return relative >= (uint)this._count ? _Empty : this._coefficients.AsSpan((int)relative * 64, 64);
  }

  /// <summary>The next block in coding order, which the decoder fills in.</summary>
  public Span<short> Append() {
    if ((this._count + 1) * 64 > this._coefficients.Length)
      throw new InvalidDataException("Lepton partition codes more blocks than its rows hold.");

    return this._coefficients.AsSpan(this._count++ * 64, 64);
  }

  /// <summary>The block at <paramref name="position"/> for writing, growing the stored range to it.</summary>
  public Span<short> BlockForWriting(int position) {
    var relative = position - this.Offset;
    if (relative < 0 || (relative + 1) * 64 > this._coefficients.Length)
      throw new InvalidDataException("JPEG scan addresses a block outside its component.");

    this._count = Math.Max(this._count, relative + 1);
    return this._coefficients.AsSpan(relative * 64, 64);
  }

  /// <summary>Joins the partitions' pieces of one component back into the whole component.</summary>
  public static LeptonBlockImage Merge(IReadOnlyList<LeptonBlockImage> parts) {
    var total = 0;
    foreach (var part in parts) {
      if (part.Offset != total)
        throw new InvalidDataException("Lepton partitions do not cover the image in sequence.");
      total += part._count;
    }

    var coefficients = new short[total * 64];
    var at = 0;
    foreach (var part in parts) {
      part._coefficients.AsSpan(0, part._count * 64).CopyTo(coefficients.AsSpan(at));
      at += part._count * 64;
    }

    return new(parts[0].BlockWidth, parts[0].BlockHeight, 0, coefficients, total);
  }
}

/// <summary>Where one step of the row-by-row walk over all components lands.</summary>
internal readonly record struct LeptonRowSpec(int LumaY, int Component, int CurrentY, int McuRowIndex, bool LastRowToCompleteMcu, bool Skip, bool Done) {

  /// <summary>The <paramref name="index"/>-th block row in coding order: each MCU row's luma rows, then each chroma plane's.</summary>
  public static LeptonRowSpec At(int index, IReadOnlyList<LeptonBlockImage> images, int mcuRows, IReadOnlyList<int> maxCodedHeights) {
    var count = images.Count;
    Span<int> multiples = stackalloc int[count];
    var mcuMultiple = 0;
    for (var i = 0; i < count; ++i) {
      multiples[i] = images[i].BlockHeight / mcuRows;
      mcuMultiple += multiples[i];
    }

    var mcuRow = index / mcuMultiple;
    var lumaY = mcuRow * multiples[0];
    var component = count;
    var currentY = 0;
    var lastRow = false;
    var skip = false;
    var done = false;
    var place = index - mcuRow * mcuMultiple;
    for (var i = count - 1; ; --i) {
      if (place < multiples[i]) {
        component = i;
        currentY = mcuRow * multiples[i] + place;
        lastRow = place + 1 == multiples[i] && i == 0;
        if (currentY >= maxCodedHeights[i]) {
          skip = true;
          done = true;
          // Not done while any component of this MCU row still has rows to code.
          for (var j = 0; j < count - 1; ++j)
            if (mcuRow * multiples[j] < maxCodedHeights[j])
              done = false;
        }

        if (i == 0)
          lumaY = currentY;
        break;
      }

      place -= multiples[i];
      if (i == 0) {
        skip = true;
        done = true;
        break;
      }
    }

    return new(lumaY, component, currentY, mcuRow, lastRow, skip, done);
  }
}

/// <summary>How much of each component a truncated JPEG actually contains.</summary>
internal sealed class LeptonTruncation {
  private readonly int[] _codedHeights;
  private readonly int[] _codedBlocks;

  public int McuRows { get; }

  public LeptonTruncation(LeptonJpegHeader header) {
    this.McuRows = header.McuRows;
    this._codedHeights = new int[header.ComponentCount];
    this._codedBlocks = new int[header.ComponentCount];
    for (var i = 0; i < header.ComponentCount; ++i) {
      this._codedHeights[i] = header.Components[i].BlockRows;
      this._codedBlocks[i] = header.Components[i].BlockCount;
    }
  }

  /// <summary>Block rows of each component that are coded (rounded up to whole MCU rows).</summary>
  public IReadOnlyList<int> CodedHeights => this._codedHeights;

  /// <summary>Blocks of each component that are coded.</summary>
  public IReadOnlyList<int> CodedBlocks => this._codedBlocks;

  /// <summary>Limits coding to the blocks up to the last one each component reached before the data ended.</summary>
  public void Truncate(LeptonJpegHeader header, ReadOnlySpan<uint> maxPositions) {
    for (var i = 0; i < this._codedHeights.Length; ++i) {
      if (maxPositions[i] == uint.MaxValue)
        throw new InvalidDataException("Lepton truncation position is invalid.");

      var info = header.Components[i];
      var blocks = (long)maxPositions[i] + 1;
      var rows = (int)Math.Min((blocks + info.BlockColumns - 1) / info.BlockColumns, info.BlockRows);
      var ratio = info.BlockRows / this.McuRows;
      while (rows % ratio != 0 && rows < info.BlockRows)
        ++rows;

      this._codedHeights[i] = rows;
      this._codedBlocks[i] = (int)Math.Min(blocks, int.MaxValue);
    }
  }
}
