using System;

namespace FileFormat.Codecs.H266;

/// <summary>Finds the block edges the deblocking filter smooths, and how much (clauses 8.8.3.3 to 8.8.3.5).</summary>
internal sealed partial class H266PictureDecoder {

  // Per direction (0 across vertical edges, 1 across horizontal ones) and 4x4 cell, for the edge at its left or top side.
  // Luma: the strength in two bits, then three bits each for how far the filter may reach to either side.
  // Chroma: two bits of strength for Cb, two for Cr.
  private readonly byte[][] _lumaEdges = [[], []];
  private readonly byte[][] _chromaEdges = [[], []];

  private void _BeginEdges(int cells) {
    for (var i = 0; i < 2; ++i) {
      _Clear(ref this._lumaEdges[i], cells);
      _Clear(ref this._chromaEdges[i], cells);
    }
  }

  private int _CtbAt(int x, int y) => (y >> this._ctbLog2) * this._pps.WidthInCtbs + (x >> this._ctbLog2);

  private void _FindEdges() {
    if (this._slice.IsDeblockingDisabled)
      return;

    var cu = this._cu;
    for (var i = 0; i < cu.UnitCount; ++i) {
      var unit = cu.Units[i];
      for (var j = 0; j < unit.BlockCount; ++j) {
        var block = unit.Blocks[j];
        if (block.Component == 2)
          continue;

        for (var direction = 0; direction < 2; ++direction)
          if (block.Component == 0)
            this._FindLumaEdge(unit, block, direction);
          else
            this._FindChromaEdge(unit, block, direction);
      }
    }
  }

  private static bool _IsBoundary(int[] boundaries, int position) => Array.IndexOf(boundaries, position) >= 0;

  /// <summary>Whether the filters may look across the side of a block (filterEdgeFlag of clause 8.8.3.2).</summary>
  private bool _IsFilteredAcross(int x, int y, int direction) {
    var position = direction == 0 ? x : y;
    if (position == 0)
      return false;

    if ((position & this._ctbMask) != 0)
      return true;

    var here = this._CtbAt(x, y);
    var there = here - (direction == 0 ? 1 : this._pps.WidthInCtbs);
    if (this._sliceOf[there] is not { } other)
      return false;

    if (other != this._current) {
      if (!this._pps.IsFilteredAcrossSlices)
        return false;

      var otherSubpicture = other.Header.Subpicture;
      if (otherSubpicture != this._slice.Subpicture
          && !(this._sps.IsSubpictureFilteredAcross[otherSubpicture] && this._sps.IsSubpictureFilteredAcross[this._slice.Subpicture]))
        return false;
    }

    return this._pps.IsFilteredAcrossTiles || !this._IsTileStart(x, y, direction);
  }

  private bool _IsTileStart(int x, int y, int direction) {
    if (direction == 0) {
      var column = x >> this._ctbLog2;
      return this._pps.ColumnStarts[this._pps.ColumnOf[column]] == column;
    }

    var row = y >> this._ctbLog2;
    return this._pps.RowStarts[this._pps.RowOf[row]] == row;
  }

  private void _FindLumaEdge(H266TransformUnit unit, H266TransformBlock block, int direction) {
    var cu = this._cu;
    var isVertical = direction == 0;
    var position = isVertical ? block.X : block.Y;
    var start = isVertical ? cu.X : cu.Y;
    var hasSubblocks = (cu.IsAffine || cu.IsSubblockMerged) && (isVertical ? cu.Width : cu.Height) > 8;
    if ((position & 3) == 0 && this._IsFilteredAcross(block.X, block.Y, direction)
        && !_IsBoundary(isVertical ? this._header.VerticalBoundaries : this._header.HorizontalBoundaries, position)) {
      var depth = isVertical ? block.Width : block.Height;
      var length = isVertical ? block.Height : block.Width;
      var otherSlice = this._sliceOf[this._CtbAt(block.X - (isVertical ? 1 : 0), block.Y - (isVertical ? 0 : 1))]!;
      for (var i = 0; i < length; i += 4) {
        var x = block.X + (isVertical ? 0 : i);
        var y = block.Y + (isVertical ? i : 0);
        var otherX = x - (isVertical ? 1 : 0);
        var otherY = y - (isVertical ? 0 : 1);
        var strength = this._FindLumaStrength(unit, x, y, otherX, otherY, otherSlice.References, start - position, hasSubblocks);
        var at = (y >> 2) * this._motionStride + (x >> 2);
        this._lumaEdges[direction][at] = strength == 0
          ? (byte)0
          : this._FindReach(strength, otherX, otherY, depth, hasSubblocks, isVertical);
      }
    }

    if (hasSubblocks)
      this._FindSubblockEdges(block, start, direction);
  }

  private byte _FindReach(int strength, int otherX, int otherY, int depth, bool hasSubblocks, bool isVertical) {
    var flags = this._transformFlags[0][(otherY >> 2) * this._motionStride + (otherX >> 2)];
    var (before, after) = (1, 1);
    if ((flags & (isVertical ? H266TransformFlags.IsWide8 : H266TransformFlags.IsHigh8)) != 0 && depth > 4) {
      before = (flags & (isVertical ? H266TransformFlags.IsWide32 : H266TransformFlags.IsHigh32)) != 0 ? 7 : 3;
      after = depth >= 32 ? 7 : 3;
    }

    if (hasSubblocks)
      after = Math.Min(5, after);
    if ((this._cuFlags[this._CellOf(otherX, otherY)] & H266BlockFlags.Subblock) != 0)
      before = Math.Min(5, before);

    return (byte)(strength | before << 2 | after << 5);
  }

  /// <returns>-1 when the prediction of the blocks does not settle the strength.</returns>
  private int _FindCommonStrength(int otherCell, int tree, H266BlockFlags bdpcm, bool isCombined) {
    var cu = this._cu;
    var flags = this._cuFlags[otherCell];
    if (cu.IsBdpcm[tree] && (flags & bdpcm) != 0)
      return 0;

    return cu.Mode == H266CodingMode.Intra || this._modes[tree][otherCell] == H266CodingMode.Intra
           || isCombined || (flags & H266BlockFlags.Combined) != 0
      ? 2
      : -1;
  }

  private int _FindLumaStrength(
    H266TransformUnit unit, int x, int y, int otherX, int otherY, H266Reference[][] otherReferences, int offset, bool hasSubblocks) {
    var cu = this._cu;
    var otherCell = this._CellOf(otherX, otherY);
    var strength = this._FindCommonStrength(otherCell, 0, H266BlockFlags.LumaBdpcm, cu.IsCombined);
    if (strength >= 0)
      return strength;

    if (unit.IsCoded[0] || (this._transformFlags[0][(otherY >> 2) * this._motionStride + (otherX >> 2)] & H266TransformFlags.HasLuma) != 0)
      return 1;

    // Within a coding block only the edges of subblocks remain.
    if (offset != 0 && ((offset & 7) != 0 || !hasSubblocks))
      return 0;

    return this._modes[0][otherCell] != cu.Mode || this._HaveDifferentMotion(this._MotionAt(x, y), this._MotionAt(otherX, otherY), otherReferences)
      ? 1
      : 0;
  }

  private void _FindSubblockEdges(H266TransformBlock block, int start, int direction) {
    var isVertical = direction == 0;
    var position = isVertical ? block.X : block.Y;
    var depth = isVertical ? block.Width : block.Height;
    var length = isVertical ? block.Height : block.Width;
    var boundaries = isVertical ? this._header.VerticalBoundaries : this._header.HorizontalBoundaries;
    for (var i = 8 - ((position - start) & 7); i < depth; i += 8) {
      if (_IsBoundary(boundaries, position + i))
        continue;

      var reach = i == 4 || i == depth - 4 ? 1 : i == 8 || i == depth - 8 ? 2 : 3;
      for (var j = 0; j < length; j += 4) {
        var x = block.X + (isVertical ? i : j);
        var y = block.Y + (isVertical ? j : i);
        if (this._HaveDifferentMotion(
              this._MotionAt(x, y), this._MotionAt(x - (isVertical ? 1 : 0), y - (isVertical ? 0 : 1)), this._references))
          this._lumaEdges[direction][(y >> 2) * this._motionStride + (x >> 2)] = (byte)(1 | reach << 2 | reach << 5);
      }
    }
  }

  private bool _HaveDifferentMotion(in H266Motion here, in H266Motion there, H266Reference[][] otherReferences) {
    if (here.Prediction == H266Prediction.Palette)
      return false;
    if (here.Prediction == H266Prediction.BlockCopy)
      return _AreFar(here.Vector[0], there.Vector[0]);

    var isBoth = here.Prediction == H266Prediction.Both;
    if (isBoth != (there.Prediction == H266Prediction.Both))
      return true;

    var references = this._references;
    if (!isBoth) {
      var list = here.Prediction - 1;
      var otherList = there.Prediction - 1;
      return !references[list][here.Reference[list]].IsSamePicture(otherReferences[otherList][there.Reference[otherList]])
        || _AreFar(here.Vector[list], there.Vector[otherList]);
    }

    var first = references[0][here.Reference[0]];
    var second = references[1][here.Reference[1]];
    var otherFirst = otherReferences[0][there.Reference[0]];
    var otherSecond = otherReferences[1][there.Reference[1]];
    var isStraight = first.IsSamePicture(otherFirst) && second.IsSamePicture(otherSecond);
    var isCrossed = first.IsSamePicture(otherSecond) && second.IsSamePicture(otherFirst);
    return !(isStraight && !_AreFar(here.Vector[0], there.Vector[0]) && !_AreFar(here.Vector[1], there.Vector[1]))
      && !(isCrossed && !_AreFar(here.Vector[0], there.Vector[1]) && !_AreFar(here.Vector[1], there.Vector[0]));

    // Half a sample or more.
    static bool _AreFar(H266Vector a, H266Vector b) => Math.Abs(a.X - b.X) >= 8 || Math.Abs(a.Y - b.Y) >= 8;
  }

  private void _FindChromaEdge(H266TransformUnit unit, H266TransformBlock block, int direction) {
    var isVertical = direction == 0;
    var position = isVertical ? block.X : block.Y;
    var grid = 8 << (isVertical ? this._shiftX : this._shiftY);
    if ((position & (grid - 1)) != 0 || !this._IsFilteredAcross(block.X, block.Y, direction)
        || _IsBoundary(isVertical ? this._header.VerticalBoundaries : this._header.HorizontalBoundaries, position))
      return;

    var cu = this._cu;
    var length = isVertical ? block.Height << this._shiftY : block.Width << this._shiftX;
    for (var i = 0; i < length; i += 4) {
      var x = block.X + (isVertical ? 0 : i);
      var y = block.Y + (isVertical ? i : 0);
      var otherX = x - (isVertical ? 1 : 0);
      var otherY = y - (isVertical ? 0 : 1);
      var isCombined = cu.HasLuma ? cu.IsCombined : (this._cuFlags[this._CellOf(x, y)] & H266BlockFlags.Combined) != 0;
      var strength = this._FindCommonStrength(this._CellOf(otherX, otherY), 1, H266BlockFlags.ChromaBdpcm, isCombined);
      int cb, cr;
      if (strength >= 0)
        cb = cr = strength;
      else {
        var flags = this._transformFlags[1][(otherY >> 2) * this._motionStride + (otherX >> 2)];
        var isJoint = unit.IsJoint || (flags & H266TransformFlags.IsJoint) != 0;
        cb = isJoint || unit.IsCoded[1] || (flags & H266TransformFlags.HasCb) != 0 ? 1 : 0;
        cr = isJoint || unit.IsCoded[2] || (flags & H266TransformFlags.HasCr) != 0 ? 1 : 0;
      }

      this._chromaEdges[direction][(y >> 2) * this._motionStride + (x >> 2)] = (byte)(cb | cr << 2);
    }
  }
}
