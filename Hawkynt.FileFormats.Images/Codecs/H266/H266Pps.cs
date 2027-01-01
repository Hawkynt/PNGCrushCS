using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>A window or border given by its four distances from the edges of a picture, in luma samples.</summary>
internal readonly record struct H266Window(int Left, int Right, int Top, int Bottom);

/// <summary>The offsets of the deblocking thresholds per colour component.</summary>
internal sealed class H266DeblockingOffsets {

  internal readonly int[] Beta = new int[3];
  internal readonly int[] Tc = new int[3];

  internal static H266DeblockingOffsets Read(H266BitReader reader, bool hasChroma) {
    var result = new H266DeblockingOffsets();
    for (var i = 0; i < 3; ++i) {
      if (i > 0 && !hasChroma) {
        result.Beta[i] = result.Beta[0];
        result.Tc[i] = result.Tc[0];
        continue;
      }

      result.Beta[i] = 2 * reader.Se(-12, 12, "beta_offset_div2");
      result.Tc[i] = 2 * reader.Se(-12, 12, "tc_offset_div2");
    }

    return result;
  }
}

/// <summary>A picture parameter set (clause 7.3.2.5) and what follows from it.</summary>
internal sealed class H266Pps {

  internal H266Sps Sps = null!;
  internal int Id;
  internal bool HasMixedNalUnitTypes;
  internal int Width, Height, WidthInCtbs, HeightInCtbs;
  internal H266Window Cropping, Scaling;
  internal bool HasOutputFlag;
  internal int[] SubpictureIds = [];

  /// <summary>The first coding tree block of every tile column and row, and the end of the last.</summary>
  internal int[] ColumnStarts = [], RowStarts = [];

  /// <summary>Per coding tree block column and row, the tile column or row it lies in.</summary>
  internal int[] ColumnOf = [], RowOf = [];

  internal int TileColumns => this.ColumnStarts.Length - 1;
  internal int TileRows => this.RowStarts.Length - 1;
  internal int TileCount => this.TileColumns * this.TileRows;

  internal bool IsFilteredAcrossTiles, IsFilteredAcrossSlices;
  internal bool HasRectangularSlices = true;

  /// <summary>The addresses of the coding tree blocks of every rectangular slice, or of every tile.</summary>
  internal int[][] Slices = [];
  internal int[] SliceCountOfSubpicture = [];

  internal bool HasCabacInitFlag, HasSecondListIndex;
  internal readonly int[] DefaultActiveReferences = new int[2];
  internal bool HasWeightedPrediction, HasWeightedBiprediction;
  internal int WraparoundOffset;
  internal int InitialQp;
  internal bool HasCuQpDelta;
  internal bool HasChromaToolOffsets, HasSliceChromaQpOffsets;
  internal readonly int[] ChromaQpOffsets = new int[3];
  internal int[][] ChromaQpOffsetList = [];
  internal bool HasDeblockingOverride, IsDeblockingDisabled;
  internal H266DeblockingOffsets Deblocking = new();
  internal bool IsDeblockingInPictureHeader, AreListsInPictureHeader, IsSaoInPictureHeader, IsAlfInPictureHeader;
  internal bool AreWeightsInPictureHeader, IsQpDeltaInPictureHeader;
  internal bool HasPictureHeaderExtension, HasSliceHeaderExtension;

  internal static int ReadSpsId(H266NalUnit unit) {
    var reader = new H266BitReader(unit.Payload);
    reader.Skip(6);
    return reader.Int(4);
  }

  internal static H266Pps Read(H266NalUnit unit, H266Sps sps) {
    var reader = new H266BitReader(unit.Payload);
    var pps = new H266Pps { Sps = sps, Id = reader.Int(6) };
    reader.Skip(4);
    pps.HasMixedNalUnitTypes = reader.Flag();
    pps._ReadGeometry(reader, sps);
    pps._ReadCoding(reader, sps);
    return pps;
  }

  private void _ReadGeometry(H266BitReader reader, H266Sps sps) {
    this.Width = reader.Ue(sps.MaxWidth, "pps_pic_width_in_luma_samples");
    this.Height = reader.Ue(sps.MaxHeight, "pps_pic_height_in_luma_samples");
    var unit = Math.Max(8, 1 << sps.MinCbLog2);
    if (this.Width == 0 || this.Height == 0 || this.Width % unit != 0 || this.Height % unit != 0)
      throw new InvalidDataException($"An H.266 picture of {this.Width}x{this.Height} samples is no multiple of {unit}.");

    var isFullSize = this.Width == sps.MaxWidth && this.Height == sps.MaxHeight;
    if (!isFullSize && !sps.HasResolutionChange && !sps.HasInterLayerPrediction && sps.LayerId == 0)
      throw new InvalidDataException(
        $"An H.266 picture of {this.Width}x{this.Height} samples belongs to a sequence of {sps.MaxWidth}x{sps.MaxHeight} that may not change its size.");

    this.WidthInCtbs = H266Math.CeilShift(this.Width, sps.CtbLog2);
    this.HeightInCtbs = H266Math.CeilShift(this.Height, sps.CtbLog2);
    if (reader.Flag())
      this.Cropping = new(
        reader.Ue(this.Width, "pps_conf_win_left_offset") << sps.ShiftX,
        reader.Ue(this.Width, "pps_conf_win_right_offset") << sps.ShiftX,
        reader.Ue(this.Height, "pps_conf_win_top_offset") << sps.ShiftY,
        reader.Ue(this.Height, "pps_conf_win_bottom_offset") << sps.ShiftY);
    else if (isFullSize)
      this.Cropping = new(sps.CropLeft, sps.CropRight, sps.CropTop, sps.CropBottom);

    if (this.Cropping.Left + this.Cropping.Right >= this.Width || this.Cropping.Top + this.Cropping.Bottom >= this.Height)
      throw new InvalidDataException("The conformance window of an H.266 picture leaves nothing of it.");

    this.Scaling = this.Cropping;
    if (reader.Flag())
      this.Scaling = new(
        reader.Se(-15 * this.Width, this.Width, "pps_scaling_win_left_offset") << sps.ShiftX,
        reader.Se(-15 * this.Width, this.Width, "pps_scaling_win_right_offset") << sps.ShiftX,
        reader.Se(-15 * this.Height, this.Height, "pps_scaling_win_top_offset") << sps.ShiftY,
        reader.Se(-15 * this.Height, this.Height, "pps_scaling_win_bottom_offset") << sps.ShiftY);

    if (this.Scaling.Left + this.Scaling.Right >= this.Width || this.Scaling.Top + this.Scaling.Bottom >= this.Height)
      throw new InvalidDataException("The scaling window of an H.266 picture leaves nothing of it.");

    this.HasOutputFlag = reader.Flag();
    var isUnpartitioned = reader.Flag();
    var count = sps.SubpictureCount;
    this.SubpictureIds = new int[count];
    int[]? ids = sps.SubpictureIds;
    if (reader.Flag()) {
      if (!isUnpartitioned)
        reader.Ue(count - 1, "pps_num_subpics_minus1");

      reader.Ue(sps.SubpictureIdBits - 1, "pps_subpic_id_len_minus1");
      ids = new int[count];
      for (var i = 0; i < (isUnpartitioned ? 1 : count); ++i)
        ids[i] = reader.Int(sps.SubpictureIdBits);
    }

    for (var i = 0; i < count; ++i)
      this.SubpictureIds[i] = sps.HasExplicitSubpictureIds && ids != null ? ids[i] : i;

    this.SliceCountOfSubpicture = new int[count];
    if (isUnpartitioned) {
      this.ColumnStarts = [0, this.WidthInCtbs];
      this.RowStarts = [0, this.HeightInCtbs];
      this._MapTiles();
      this.Slices = [this._TileCtbs(0)];
      this.SliceCountOfSubpicture[0] = 1;
      return;
    }

    this._ReadPartitions(reader, sps);
    this._isPartitioned = true;
  }

  private bool _isPartitioned;

  private void _ReadPartitions(H266BitReader reader, H266Sps sps) {
    if (reader.Int(2) != sps.CtbLog2 - 5)
      throw new InvalidDataException("An H.266 picture parameter set states another coding tree block size than its sequence.");

    var columns = reader.Ue(Math.Min(this.WidthInCtbs, 30) - 1, "pps_num_exp_tile_columns_minus1") + 1;
    var rows = reader.Ue(this.HeightInCtbs - 1, "pps_num_exp_tile_rows_minus1") + 1;
    this.ColumnStarts = _ReadTileSizes(reader, columns, this.WidthInCtbs);
    this.RowStarts = _ReadTileSizes(reader, rows, this.HeightInCtbs);
    this._MapTiles();

    var isSingleSlicePerSubpicture = false;
    if (this.TileCount > 1) {
      this.IsFilteredAcrossTiles = reader.Flag();
      this.HasRectangularSlices = reader.Flag();
    }

    if (!this.HasRectangularSlices) {
      this.Slices = new int[this.TileCount][];
      for (var i = 0; i < this.TileCount; ++i)
        this.Slices[i] = this._TileCtbs(i);
    } else {
      isSingleSlicePerSubpicture = reader.Flag();
      if (isSingleSlicePerSubpicture)
        this._MapSubpictureSlices(sps);
      else
        this._ReadSlices(reader, sps);
    }

    if (!this.HasRectangularSlices || isSingleSlicePerSubpicture || this.Slices.Length > 1)
      this.IsFilteredAcrossSlices = reader.Flag();
  }

  private static int[] _ReadTileSizes(H266BitReader reader, int count, int size) {
    var starts = new List<int> { 0 };
    var last = 0;
    for (var i = 0; i < count; ++i) {
      if (starts[^1] >= size)
        throw new InvalidDataException("The tiles of an H.266 picture are larger than the picture.");

      last = reader.Ue(size - starts[^1] - 1, "pps_tile_size_minus1") + 1;
      starts.Add(starts[^1] + last);
    }

    while (starts[^1] < size)
      starts.Add(Math.Min(size, starts[^1] + last));

    return [.. starts];
  }

  private void _MapTiles() {
    this.ColumnOf = _Map(this.ColumnStarts);
    this.RowOf = _Map(this.RowStarts);
    if (this.TileCount > 990)
      throw new InvalidDataException($"An H.266 picture has {this.TileCount} tiles; 990 are the most.");

    return;

    static int[] _Map(int[] starts) {
      var result = new int[starts[^1]];
      for (var i = 0; i + 1 < starts.Length; ++i)
        result.AsSpan(starts[i]..starts[i + 1]).Fill(i);

      return result;
    }
  }

  private int[] _TileCtbs(int tile) {
    var result = new List<int>();
    this._AddTile(result, tile % this.TileColumns, tile / this.TileColumns);
    return [.. result];
  }

  private void _AddTile(List<int> list, int column, int row)
    => this._AddCtbs(list, this.ColumnStarts[column], this.RowStarts[row], this.ColumnStarts[column + 1], this.RowStarts[row + 1]);

  private void _AddCtbs(List<int> list, int left, int top, int right, int bottom) {
    for (var y = top; y < bottom; ++y)
    for (var x = left; x < right; ++x)
      list.Add(y * this.WidthInCtbs + x);
  }

  private void _MapSubpictureSlices(H266Sps sps) {
    this.Slices = new int[sps.SubpictureCount][];
    for (var i = 0; i < this.Slices.Length; ++i) {
      var list = new List<int>();
      var left = sps.SubpictureLeft[i];
      var top = sps.SubpictureTop[i];
      var right = Math.Min(this.WidthInCtbs, left + sps.SubpictureWidth[i]);
      var bottom = Math.Min(this.HeightInCtbs, top + sps.SubpictureHeight[i]);
      if (!sps.HasSubpictures)
        (left, top, right, bottom) = (0, 0, this.WidthInCtbs, this.HeightInCtbs);

      // In tile order, whether the subpicture covers tiles or a part of one.
      for (var row = 0; row < this.TileRows; ++row)
      for (var column = 0; column < this.TileColumns; ++column)
        this._AddCtbs(
          list,
          Math.Max(left, this.ColumnStarts[column]),
          Math.Max(top, this.RowStarts[row]),
          Math.Min(right, this.ColumnStarts[column + 1]),
          Math.Min(bottom, this.RowStarts[row + 1]));

      if (list.Count == 0)
        throw new InvalidDataException($"Subpicture {i} of an H.266 picture lies outside of it.");

      this.Slices[i] = [.. list];
      this.SliceCountOfSubpicture[i] = 1;
    }
  }

  private void _ReadSlices(H266BitReader reader, H266Sps sps) {
    var count = reader.Ue(999, "pps_num_slices_in_pic_minus1") + 1;
    var hasDelta = count > 2 && reader.Flag();
    var slices = new List<int[]>(count);
    var tile = 0;
    var previousHeight = 1;
    while (slices.Count < count) {
      var column = tile % this.TileColumns;
      var row = tile / this.TileColumns;
      if (row >= this.TileRows)
        throw new InvalidDataException("The slices of an H.266 picture reach beyond its last tile.");

      var isLast = slices.Count == count - 1;
      int width, height;
      if (isLast) {
        width = this.TileColumns - column;
        height = this.TileRows - row;
      } else {
        width = column != this.TileColumns - 1 ? reader.Ue(this.TileColumns - 1 - column, "pps_slice_width_in_tiles_minus1") + 1 : 1;
        height = row == this.TileRows - 1 ? 1
          : hasDelta || column == 0 ? reader.Ue(this.TileRows - 1 - row, "pps_slice_height_in_tiles_minus1") + 1
          : previousHeight;
      }

      previousHeight = height;
      var tileHeight = this.RowStarts[row + 1] - this.RowStarts[row];
      if (!isLast && width == 1 && height == 1 && tileHeight > 1)
        this._ReadSlicesInTile(reader, slices, count, column, row, tileHeight);
      else {
        if (row + height > this.TileRows)
          throw new InvalidDataException("A slice of an H.266 picture reaches beyond its last tile.");

        var list = new List<int>();
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          this._AddTile(list, column + x, row + y);

        slices.Add([.. list]);
      }

      if (slices.Count >= count)
        break;

      if (hasDelta)
        tile += reader.Se(-tile, this.TileCount - 1 - tile, "pps_tile_idx_delta_val");
      else {
        tile += width;
        if (tile % this.TileColumns == 0)
          tile += (height - 1) * this.TileColumns;
      }
    }

    this.Slices = [.. slices];
    var covered = new bool[this.WidthInCtbs * this.HeightInCtbs];
    foreach (var slice in this.Slices) {
      foreach (var address in slice) {
        if (covered[address])
          throw new InvalidDataException("Two slices of an H.266 picture cover the same coding tree block.");

        covered[address] = true;
      }

      var x = slice[0] % this.WidthInCtbs;
      var y = slice[0] / this.WidthInCtbs;
      for (var i = 0; i < sps.SubpictureCount; ++i)
        if (x >= sps.SubpictureLeft[i] && x < sps.SubpictureLeft[i] + sps.SubpictureWidth[i]
            && y >= sps.SubpictureTop[i] && y < sps.SubpictureTop[i] + sps.SubpictureHeight[i])
          ++this.SliceCountOfSubpicture[i];
    }
  }

  private void _ReadSlicesInTile(H266BitReader reader, List<int[]> slices, int count, int column, int row, int tileHeight) {
    var explicitCount = reader.Ue(tileHeight - 1, "pps_num_exp_slices_in_tile");
    var top = this.RowStarts[row];
    var bottom = this.RowStarts[row + 1];
    var height = tileHeight;
    for (var i = 0; top < bottom; ++i) {
      if (slices.Count >= count)
        throw new InvalidDataException($"A tile of an H.266 picture has more slices than the {count} the picture states.");

      if (i < explicitCount)
        height = reader.Ue(bottom - top - 1, "pps_exp_slice_height_in_ctus_minus1") + 1;

      var list = new List<int>();
      this._AddCtbs(list, this.ColumnStarts[column], top, this.ColumnStarts[column + 1], Math.Min(bottom, top + height));
      slices.Add([.. list]);
      top += height;
    }
  }

  private void _ReadCoding(H266BitReader reader, H266Sps sps) {
    this.HasCabacInitFlag = reader.Flag();
    for (var i = 0; i < 2; ++i)
      this.DefaultActiveReferences[i] = reader.Ue(14, "pps_num_ref_idx_default_active_minus1") + 1;

    this.HasSecondListIndex = reader.Flag();
    this.HasWeightedPrediction = reader.Flag();
    this.HasWeightedBiprediction = reader.Flag();
    if (reader.Flag()) {
      var width = this.Width >> sps.MinCbLog2;
      this.WraparoundOffset = (width - reader.Ue(Math.Max(0, width - (sps.CtbSize >> sps.MinCbLog2) - 2), "pps_pic_width_minus_wraparound_offset")) << sps.MinCbLog2;
    }

    this.InitialQp = 26 + reader.Se(-26 - sps.QpBdOffset, 37, "pps_init_qp_minus26");
    this.HasCuQpDelta = reader.Flag();
    this.HasChromaToolOffsets = reader.Flag();
    if (this.HasChromaToolOffsets) {
      this.ChromaQpOffsets[0] = reader.Se(-12, 12, "pps_cb_qp_offset");
      this.ChromaQpOffsets[1] = reader.Se(-12, 12, "pps_cr_qp_offset");
      var hasJoint = reader.Flag();
      if (hasJoint)
        this.ChromaQpOffsets[2] = reader.Se(-12, 12, "pps_joint_cbcr_qp_offset_value");

      this.HasSliceChromaQpOffsets = reader.Flag();
      if (reader.Flag()) {
        this.ChromaQpOffsetList = new int[reader.Ue(5, "pps_chroma_qp_offset_list_len_minus1") + 1][];
        for (var i = 0; i < this.ChromaQpOffsetList.Length; ++i)
          this.ChromaQpOffsetList[i] = [
            reader.Se(-12, 12, "pps_cb_qp_offset_list"),
            reader.Se(-12, 12, "pps_cr_qp_offset_list"),
            hasJoint ? reader.Se(-12, 12, "pps_joint_cbcr_qp_offset_list") : 0,
          ];
      }
    }

    if (reader.Flag()) {
      this.HasDeblockingOverride = reader.Flag();
      this.IsDeblockingDisabled = reader.Flag();
      this.IsDeblockingInPictureHeader = this._isPartitioned && this.HasDeblockingOverride && reader.Flag();
      if (!this.IsDeblockingDisabled)
        this.Deblocking = H266DeblockingOffsets.Read(reader, this.HasChromaToolOffsets);
    }

    if (this._isPartitioned) {
      this.AreListsInPictureHeader = reader.Flag();
      this.IsSaoInPictureHeader = reader.Flag();
      this.IsAlfInPictureHeader = reader.Flag();
      this.AreWeightsInPictureHeader
        = (this.HasWeightedPrediction || this.HasWeightedBiprediction) && this.AreListsInPictureHeader && reader.Flag();
      this.IsQpDeltaInPictureHeader = reader.Flag();
    }

    this.HasPictureHeaderExtension = reader.Flag();
    this.HasSliceHeaderExtension = reader.Flag();
  }
}
