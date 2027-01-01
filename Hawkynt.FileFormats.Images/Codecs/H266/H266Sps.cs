using System;
using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>How far blocks may be split: one set for luma or a single tree, one for chroma (clause 7.4.3.4).</summary>
internal struct H266PartitionLimits {
  internal int MinQtLog2;
  internal int MaxMttDepth;
  internal int MaxBtLog2;
  internal int MaxTtLog2;

  internal static H266PartitionLimits Read(H266BitReader reader, H266Sps sps, int maxBtLimit, H266PartitionLimits fallback = default) {
    var ctb = sps.CtbLog2;
    var limits = new H266PartitionLimits {
      MinQtLog2 = sps.MinCbLog2 + reader.Ue(Math.Min(6, ctb) - sps.MinCbLog2, "log2_diff_min_qt_min_cb"),
      MaxMttDepth = reader.Ue(2 * (ctb - sps.MinCbLog2), "max_mtt_hierarchy_depth"),
    };
    if (limits.MaxMttDepth == 0) {
      limits.MaxBtLog2 = limits.MinQtLog2 + fallback.MaxBtLog2 - fallback.MinQtLog2;
      limits.MaxTtLog2 = limits.MinQtLog2 + fallback.MaxTtLog2 - fallback.MinQtLog2;
      return limits;
    }

    limits.MaxBtLog2 = limits.MaxTtLog2 = limits.MinQtLog2;

    limits.MaxBtLog2 += reader.Ue(maxBtLimit - limits.MinQtLog2, "log2_diff_max_bt_min_qt");
    limits.MaxTtLog2 += reader.Ue(Math.Min(6, ctb) - limits.MinQtLog2, "log2_diff_max_tt_min_qt");
    return limits;
  }
}

/// <summary>A sequence parameter set (clauses 7.3.2.4 and 7.4.3.4).</summary>
internal sealed class H266Sps {

  /// <summary>The most luma samples a picture has at any level (Table A.1).</summary>
  private const long _MAX_PICTURE_SAMPLES = 80_216_064;

  internal byte[] Payload = [];
  internal int Id, VpsId, LayerId, MaxSublayers;
  internal int ChromaFormat, ShiftX, ShiftY;
  internal int CtbLog2, CtbSize;
  internal bool HasResampling, HasResolutionChange;
  internal int MaxWidth, MaxHeight;
  internal int CropLeft, CropRight, CropTop, CropBottom;

  internal bool HasSubpictures;
  internal int SubpictureCount = 1, SubpictureIdBits;
  internal bool HasExplicitSubpictureIds;
  internal int[] SubpictureLeft = [0], SubpictureTop = [0], SubpictureWidth = [], SubpictureHeight = [];
  internal bool[] IsSubpictureTreatedAsPicture = [true], IsSubpictureFilteredAcross = [false];
  internal int[]? SubpictureIds;

  internal int BitDepth, QpBdOffset, TransformRange = 15;
  internal bool HasWavefront, HasEntryPoints;
  internal int PocLsbBits, PocMsbCycleBits;
  internal int ExtraPictureHeaderBits, ExtraSliceHeaderBits;
  internal int MaxDecodedPictures = 1, MaxReorderPictures, MaxLatencyIncrease;
  internal bool HasDpbParameters;

  internal int MinCbLog2;
  internal bool HasPartitionOverride, HasDualTree;
  internal H266PartitionLimits IntraLuma, IntraChroma, Inter;
  internal int MaxTbLog2;
  internal bool HasTransformSkip, HasBdpcm, HasMts, HasExplicitMtsIntra, HasExplicitMtsInter, HasLfnst;
  internal int MaxTsLog2;
  internal bool HasJointCbCr;
  internal readonly sbyte[][] ChromaQpTables = [[], [], []];
  internal bool HasSao, HasAlf, HasCcAlf, HasLmcs;
  internal bool HasWeightedPrediction, HasWeightedBiprediction;
  internal bool HasLongTermReferences, HasInterLayerPrediction, HasIdrReferenceLists;
  internal readonly H266ReferenceListStructure[][] ReferenceLists = [[], []];
  internal bool HasWraparound, HasTemporalMvp, HasSubblockTemporalMvp, HasAmvr;
  internal bool HasBdof, HasBdofControl, HasSmvd, HasDmvr, HasDmvrControl, HasMmvd, HasMmvdFullPelOnly;
  internal int MaxMergeCandidates, MaxSubblockMergeCandidates, MaxGpmCandidates, MaxIbcMergeCandidates;
  internal bool HasSbt, HasAffine, HasSixParameterAffine, HasAffineAmvr, HasProf, HasProfControl;
  internal bool HasBcw, HasCiip, HasGpm;
  internal int ParallelMergeLog2;
  internal bool HasIsp, HasMrl, HasMip, HasCclm, IsChromaHorizontallyCollocated = true, IsChromaVerticallyCollocated = true;
  internal bool HasPalette, HasAct, HasIbc;
  internal int MinQpPrimeTs = 4;
  internal bool HasLadf;
  internal int[] LadfOffsets = [], LadfThresholds = [];
  internal bool HasScalingLists, IsLfnstUnscaled, IsAlternativeColourUnscaled, IsDesignatedColourSpace;
  internal bool HasDependentQuantization, HasSignHiding;
  internal bool HasVirtualBoundaries, HasVirtualBoundariesInSps;
  internal int[] VerticalBoundaries = [], HorizontalBoundaries = [];
  internal bool IsFieldSequence;
  internal byte ColourPrimaries = 2, Transfer = 2, Matrix = 2;
  internal bool IsFullRange;

  /// <summary>Whether the stream says what its colours mean; otherwise the four fields above hold what it implies (unspecified).</summary>
  internal bool HasColourDescription;
  internal int ChromaLocation = -1;
  internal bool HasExtendedPrecision, HasTsRiceInSlice, HasRiceExtension, HasPersistentRice, HasReverseLast;

  internal int ChromaCount => this.ChromaFormat == 0 ? 1 : 3;

  internal static H266Sps Read(H266NalUnit unit) {
    var reader = new H266BitReader(unit.Payload);
    var sps = new H266Sps { Payload = unit.Payload, LayerId = unit.LayerId };
    sps._ReadGeometry(reader);
    sps._ReadCoding(reader);
    sps._ReadInter(reader);
    sps._ReadTools(reader);
    return sps;
  }

  private void _ReadGeometry(H266BitReader reader) {
    this.Id = reader.Int(4);
    this.VpsId = reader.Int(4);
    this.MaxSublayers = reader.Int(3) + 1;
    if (this.MaxSublayers > 7)
      throw new InvalidDataException("An H.266 sequence parameter set states eight sublayers; seven is the most.");

    this.ChromaFormat = reader.Int(2);
    this.ShiftX = this.ChromaFormat is 1 or 2 ? 1 : 0;
    this.ShiftY = this.ChromaFormat == 1 ? 1 : 0;
    this.CtbLog2 = reader.Int(2) + 5;
    this.CtbSize = 1 << this.CtbLog2;
    if (this.CtbLog2 > 7)
      throw new InvalidDataException("An H.266 sequence parameter set states a coding tree block size that is reserved.");

    this.HasDpbParameters = reader.Flag();
    if (this.HasDpbParameters)
      _SkipProfileTierLevel(reader, this.MaxSublayers - 1);

    reader.Skip(1); // sps_gdr_enabled_flag
    this.HasResampling = reader.Flag();
    this.HasResolutionChange = this.HasResampling && reader.Flag();
    this.MaxWidth = reader.Ue(25332, "sps_pic_width_max_in_luma_samples");
    this.MaxHeight = reader.Ue(25332, "sps_pic_height_max_in_luma_samples");
    if (this.MaxWidth == 0 || this.MaxHeight == 0 || (long)this.MaxWidth * this.MaxHeight > _MAX_PICTURE_SAMPLES)
      throw new InvalidDataException($"An H.266 sequence of {this.MaxWidth}x{this.MaxHeight} samples is outside every level.");

    if (reader.Flag()) {
      this.CropLeft = reader.Ue(this.MaxWidth, "sps_conf_win_left_offset") << this.ShiftX;
      this.CropRight = reader.Ue(this.MaxWidth, "sps_conf_win_right_offset") << this.ShiftX;
      this.CropTop = reader.Ue(this.MaxHeight, "sps_conf_win_top_offset") << this.ShiftY;
      this.CropBottom = reader.Ue(this.MaxHeight, "sps_conf_win_bottom_offset") << this.ShiftY;
      if (this.CropLeft + this.CropRight >= this.MaxWidth || this.CropTop + this.CropBottom >= this.MaxHeight)
        throw new InvalidDataException("The conformance window of an H.266 sequence leaves nothing of the picture.");
    }

    var width = H266Math.CeilShift(this.MaxWidth, this.CtbLog2);
    var height = H266Math.CeilShift(this.MaxHeight, this.CtbLog2);
    this.SubpictureWidth = [width];
    this.SubpictureHeight = [height];
    this.HasSubpictures = reader.Flag();
    if (this.HasSubpictures)
      this._ReadSubpictures(reader, width, height);
  }

  private void _ReadSubpictures(H266BitReader reader, int width, int height) {
    var count = this.SubpictureCount = reader.Ue(Math.Min(999, width * height - 1), "sps_num_subpics_minus1") + 1;
    if (count > 1) {
      var isIndependent = reader.Flag();
      var hasSameSize = reader.Flag();
      var widthBits = this.MaxWidth > this.CtbSize ? H266Math.CeilLog2(width) : 0;
      var heightBits = this.MaxHeight > this.CtbSize ? H266Math.CeilLog2(height) : 0;
      this.SubpictureLeft = new int[count];
      this.SubpictureTop = new int[count];
      this.SubpictureWidth = new int[count];
      this.SubpictureHeight = new int[count];
      this.IsSubpictureTreatedAsPicture = new bool[count];
      this.IsSubpictureFilteredAcross = new bool[count];
      for (var i = 0; i < count; ++i) {
        if (i == 0 || !hasSameSize) {
          if (i > 0) {
            this.SubpictureLeft[i] = reader.Int(widthBits);
            this.SubpictureTop[i] = reader.Int(heightBits);
          }

          var isLast = i == count - 1;
          this.SubpictureWidth[i] = isLast || widthBits == 0 ? width - this.SubpictureLeft[i] : reader.Int(widthBits) + 1;
          this.SubpictureHeight[i] = isLast || heightBits == 0 ? height - this.SubpictureTop[i] : reader.Int(heightBits) + 1;
        } else {
          var columns = width / this.SubpictureWidth[0];
          if (columns == 0)
            throw new InvalidDataException("The subpictures of an H.266 sequence are wider than its pictures.");

          this.SubpictureLeft[i] = i % columns * this.SubpictureWidth[0];
          this.SubpictureTop[i] = i / columns * this.SubpictureHeight[0];
          this.SubpictureWidth[i] = this.SubpictureWidth[0];
          this.SubpictureHeight[i] = this.SubpictureHeight[0];
        }

        if (this.SubpictureWidth[i] <= 0 || this.SubpictureLeft[i] + this.SubpictureWidth[i] > width
            || this.SubpictureHeight[i] <= 0 || this.SubpictureTop[i] + this.SubpictureHeight[i] > height)
          throw new InvalidDataException($"Subpicture {i} of an H.266 sequence lies outside its pictures.");

        this.IsSubpictureTreatedAsPicture[i] = isIndependent || reader.Flag();
        this.IsSubpictureFilteredAcross[i] = !isIndependent && reader.Flag();
      }
    }

    this.SubpictureIdBits = reader.Ue(15, "sps_subpic_id_len_minus1") + 1;
    this.HasExplicitSubpictureIds = reader.Flag();
    if (!this.HasExplicitSubpictureIds || !reader.Flag())
      return;

    this.SubpictureIds = new int[count];
    for (var i = 0; i < count; ++i)
      this.SubpictureIds[i] = reader.Int(this.SubpictureIdBits);
  }

  private void _ReadCoding(H266BitReader reader) {
    this.BitDepth = reader.Ue(8, "sps_bitdepth_minus8") + 8;
    this.QpBdOffset = 6 * (this.BitDepth - 8);
    this.HasWavefront = reader.Flag();
    this.HasEntryPoints = reader.Flag();
    this.PocLsbBits = reader.Int(4) + 4;
    if (this.PocLsbBits > 16)
      throw new InvalidDataException("An H.266 sequence states more than 16 bits for its picture order counts.");

    if (reader.Flag())
      this.PocMsbCycleBits = reader.Ue(32 - this.PocLsbBits - 1, "sps_poc_msb_cycle_len_minus1") + 1;

    this.ExtraPictureHeaderBits = _CountExtraBits(reader);
    this.ExtraSliceHeaderBits = _CountExtraBits(reader);
    if (this.HasDpbParameters) {
      var hasSublayers = this.MaxSublayers > 1 && reader.Flag();
      for (var i = hasSublayers ? 0 : this.MaxSublayers - 1; i < this.MaxSublayers; ++i) {
        this.MaxDecodedPictures = reader.Ue(15, "dpb_max_dec_pic_buffering_minus1") + 1;
        this.MaxReorderPictures = reader.Ue(this.MaxDecodedPictures - 1, "dpb_max_num_reorder_pics");
        this.MaxLatencyIncrease = (int)Math.Min(reader.Ue(), int.MaxValue);
      }
    }

    this.MinCbLog2 = reader.Ue(Math.Min(4, this.CtbLog2 - 2), "sps_log2_min_luma_coding_block_size_minus2") + 2;
    this.HasPartitionOverride = reader.Flag();
    this.IntraLuma = H266PartitionLimits.Read(reader, this, this.CtbLog2);
    this.HasDualTree = this.ChromaFormat != 0 && reader.Flag();
    this.IntraChroma = this.HasDualTree
      ? H266PartitionLimits.Read(reader, this, Math.Min(6, this.CtbLog2))
      : new() { MinQtLog2 = this.MinCbLog2, MaxBtLog2 = this.MinCbLog2, MaxTtLog2 = this.MinCbLog2 };
    this.Inter = H266PartitionLimits.Read(reader, this, this.CtbLog2);

    this.MaxTbLog2 = this.CtbLog2 > 5 && reader.Flag() ? 6 : 5;
    this.HasTransformSkip = reader.Flag();
    if (this.HasTransformSkip) {
      this.MaxTsLog2 = reader.Ue(3, "sps_log2_transform_skip_max_size_minus2") + 2;
      this.HasBdpcm = reader.Flag();
    }

    this.HasMts = reader.Flag();
    if (this.HasMts) {
      this.HasExplicitMtsIntra = reader.Flag();
      this.HasExplicitMtsInter = reader.Flag();
    }

    this.HasLfnst = reader.Flag();
    if (this.ChromaFormat != 0) {
      this.HasJointCbCr = reader.Flag();
      var isShared = reader.Flag();
      for (var i = 0; i < (isShared ? 1 : this.HasJointCbCr ? 3 : 2); ++i)
        this.ChromaQpTables[i] = this._ReadChromaQpTable(reader);

      if (isShared)
        this.ChromaQpTables[1] = this.ChromaQpTables[2] = this.ChromaQpTables[0];
    }

    this.HasSao = reader.Flag();
    this.HasAlf = reader.Flag();
    this.HasCcAlf = this.HasAlf && this.ChromaFormat != 0 && reader.Flag();
    this.HasLmcs = reader.Flag();
  }

  /// <summary>Maps a luma quantiser, offset by <see cref="QpBdOffset"/>, to a chroma one (equation 59).</summary>
  private sbyte[] _ReadChromaQpTable(H266BitReader reader) {
    var offset = this.QpBdOffset;
    var table = new sbyte[64 + offset];
    var qpIn = reader.Se(-26 - offset, 36, "sps_qp_table_start_minus26") + 26;
    var qpOut = qpIn;
    table[qpIn + offset] = (sbyte)qpOut;
    for (var k = qpIn - 1 + offset; k >= 0; --k)
      table[k] = (sbyte)H266Math.Clip(table[k + 1] - 1, -offset, 63);

    var points = reader.Ue(36 + 26 - qpIn, "sps_num_points_in_qp_table_minus1") + 1;
    for (var i = 0; i < points; ++i) {
      var inMinus1 = reader.Ue(255, "sps_delta_qp_in_val_minus1");
      var delta = inMinus1 ^ reader.Ue(255, "sps_delta_qp_diff_val");
      if (qpIn + inMinus1 + 1 > 63 || qpOut + delta > 63)
        throw new InvalidDataException("The chroma quantiser table of an H.266 sequence leaves the range of the quantiser.");

      for (var m = 1; m <= inMinus1 + 1; ++m)
        table[qpIn + m + offset] = (sbyte)(qpOut + (delta * m + ((inMinus1 + 1) >> 1)) / (inMinus1 + 1));

      qpIn += inMinus1 + 1;
      qpOut += delta;
    }

    for (var k = qpIn + 1 + offset; k < table.Length; ++k)
      table[k] = (sbyte)H266Math.Clip(table[k - 1] + 1, -offset, 63);

    return table;
  }

  private void _ReadInter(H266BitReader reader) {
    this.HasWeightedPrediction = reader.Flag();
    this.HasWeightedBiprediction = reader.Flag();
    this.HasLongTermReferences = reader.Flag();
    this.HasInterLayerPrediction = this.VpsId > 0 && reader.Flag();
    this.HasIdrReferenceLists = reader.Flag();
    var isSecondTheFirst = reader.Flag();
    for (var i = 0; i < (isSecondTheFirst ? 1 : 2); ++i) {
      var lists = this.ReferenceLists[i] = new H266ReferenceListStructure[reader.Ue(64, "sps_num_ref_pic_lists")];
      for (var j = 0; j < lists.Length; ++j)
        lists[j] = H266ReferenceListStructure.Read(reader, this, i, j);
    }

    if (isSecondTheFirst)
      this.ReferenceLists[1] = this.ReferenceLists[0];

    this.HasWraparound = reader.Flag();
    this.HasTemporalMvp = reader.Flag();
    this.HasSubblockTemporalMvp = this.HasTemporalMvp && reader.Flag();
    this.HasAmvr = reader.Flag();
    this.HasBdof = reader.Flag();
    this.HasBdofControl = this.HasBdof && reader.Flag();
    this.HasSmvd = reader.Flag();
    this.HasDmvr = reader.Flag();
    this.HasDmvrControl = this.HasDmvr && reader.Flag();
    this.HasMmvd = reader.Flag();
    this.HasMmvdFullPelOnly = this.HasMmvd && reader.Flag();
    this.MaxMergeCandidates = 6 - reader.Ue(5, "sps_six_minus_max_num_merge_cand");
    this.HasSbt = reader.Flag();
    this.HasAffine = reader.Flag();
    if (this.HasAffine) {
      this.MaxSubblockMergeCandidates
        = 5 - reader.Ue(this.HasSubblockTemporalMvp ? 4 : 5, "sps_five_minus_max_num_subblock_merge_cand");
      this.HasSixParameterAffine = reader.Flag();
      this.HasAffineAmvr = this.HasAmvr && reader.Flag();
      this.HasProf = reader.Flag();
      this.HasProfControl = this.HasProf && reader.Flag();
    }

    this.HasBcw = reader.Flag();
    this.HasCiip = reader.Flag();
    if (this.MaxMergeCandidates >= 2) {
      this.HasGpm = reader.Flag();
      if (this.HasGpm)
        this.MaxGpmCandidates = this.MaxMergeCandidates >= 3
          ? this.MaxMergeCandidates - reader.Ue(this.MaxMergeCandidates - 2, "sps_max_num_merge_cand_minus_max_num_gpm_cand")
          : 2;
    }

    this.ParallelMergeLog2 = reader.Ue(this.CtbLog2 - 2, "sps_log2_parallel_merge_level_minus2") + 2;
  }

  private void _ReadTools(H266BitReader reader) {
    this.HasIsp = reader.Flag();
    this.HasMrl = reader.Flag();
    this.HasMip = reader.Flag();
    this.HasCclm = this.ChromaFormat != 0 && reader.Flag();
    if (this.ChromaFormat == 1) {
      this.IsChromaHorizontallyCollocated = reader.Flag();
      this.IsChromaVerticallyCollocated = reader.Flag();
    }

    this.HasPalette = reader.Flag();
    this.HasAct = this.ChromaFormat == 3 && this.MaxTbLog2 == 5 && reader.Flag();
    if (this.HasTransformSkip || this.HasPalette)
      this.MinQpPrimeTs = 4 + 6 * reader.Ue(8, "sps_min_qp_prime_ts");

    this.HasIbc = reader.Flag();
    if (this.HasIbc)
      this.MaxIbcMergeCandidates = 6 - reader.Ue(5, "sps_six_minus_max_num_ibc_merge_cand");

    this.HasLadf = reader.Flag();
    if (this.HasLadf) {
      var intervals = reader.Int(2) + 2;
      this.LadfOffsets = new int[intervals];
      this.LadfThresholds = new int[intervals];
      this.LadfOffsets[0] = reader.Se(-63, 63, "sps_ladf_lowest_interval_qp_offset");
      for (var i = 1; i < intervals; ++i) {
        this.LadfOffsets[i] = reader.Se(-63, 63, "sps_ladf_qp_offset");
        this.LadfThresholds[i] = this.LadfThresholds[i - 1] + reader.Ue((2 << this.BitDepth) - 3, "sps_ladf_delta_threshold_minus1") + 1;
      }
    }

    this.HasScalingLists = reader.Flag();
    this.IsLfnstUnscaled = this.HasLfnst && this.HasScalingLists && reader.Flag();
    this.IsAlternativeColourUnscaled = this.HasAct && this.HasScalingLists && reader.Flag();
    this.IsDesignatedColourSpace = this.IsAlternativeColourUnscaled && reader.Flag();
    this.HasDependentQuantization = reader.Flag();
    this.HasSignHiding = reader.Flag();
    this.HasVirtualBoundaries = reader.Flag();
    this.HasVirtualBoundariesInSps = this.HasVirtualBoundaries && reader.Flag();
    if (this.HasVirtualBoundariesInSps) {
      this.VerticalBoundaries = ReadVirtualBoundaries(reader, this.MaxWidth);
      this.HorizontalBoundaries = ReadVirtualBoundaries(reader, this.MaxHeight);
    }

    if (this.HasDpbParameters && reader.Flag())
      _SkipTiming(reader, this.MaxSublayers);

    this.IsFieldSequence = reader.Flag();
    if (reader.Flag()) {
      var size = reader.Ue(1023, "sps_vui_payload_size_minus1") + 1;
      reader.Align();
      var end = reader.Position + 8 * size;
      this._ReadVui(reader);
      if (end < reader.Position)
        throw new InvalidDataException("The usability information of an H.266 sequence is longer than its stated size.");

      reader.Skip(end - reader.Position);
    }

    if (!reader.Flag() || !reader.Flag()) // sps_extension_flag, sps_range_extension_flag
      return;

    reader.Skip(7);
    this.HasExtendedPrecision = reader.Flag();
    this.HasTsRiceInSlice = this.HasTransformSkip && reader.Flag();
    this.HasRiceExtension = reader.Flag();
    this.HasPersistentRice = reader.Flag();
    this.HasReverseLast = reader.Flag();
    if (this.HasExtendedPrecision)
      this.TransformRange = Math.Max(15, Math.Min(20, this.BitDepth + 6));
  }

  private void _ReadVui(H266BitReader reader) {
    var isProgressive = reader.Flag();
    var isInterlaced = reader.Flag();
    reader.Skip(2);
    if (reader.Flag()) {
      reader.Skip(1);
      if (reader.Int(8) == 255)
        reader.Skip(32);
    }

    if (reader.Flag())
      reader.Skip(1);

    this.HasColourDescription = reader.Flag();
    if (this.HasColourDescription) {
      this.ColourPrimaries = (byte)reader.Int(8);
      this.Transfer = (byte)reader.Int(8);
      this.Matrix = (byte)reader.Int(8);
      this.IsFullRange = reader.Flag();
    }

    if (!reader.Flag())
      return;

    this.ChromaLocation = reader.Ue(6, "vui_chroma_sample_loc_type");
    if (!isProgressive || isInterlaced)
      reader.Ue(6, "vui_chroma_sample_loc_type_bottom_field");
  }

  internal static int[] ReadVirtualBoundaries(H266BitReader reader, int size) {
    var result = new int[reader.Ue(size <= 8 ? 0 : 3, "num_virtual_boundaries")];
    for (var i = 0; i < result.Length; ++i) {
      result[i] = (reader.Ue((size + 7) / 8 - 2, "virtual_boundary_pos_minus1") + 1) * 8;
      if (i > 0 && result[i] <= result[i - 1])
        throw new InvalidDataException("The virtual boundaries of an H.266 picture are not in rising order.");
    }

    return result;
  }

  private static int _CountExtraBits(H266BitReader reader) {
    var bytes = reader.Int(2);
    var count = 0;
    for (var i = 0; i < 8 * bytes; ++i)
      count += reader.Int(1);

    return count;
  }

  private static void _SkipProfileTierLevel(H266BitReader reader, int sublayersMinus1) {
    reader.Skip(8 + 8 + 2);
    if (reader.Flag()) {
      reader.Skip(71);
      reader.Skip(reader.Int(8));
    }

    reader.Align();
    var levels = 0;
    for (var i = 0; i < sublayersMinus1; ++i)
      levels += reader.Int(1);

    reader.Align();
    reader.Skip(8 * levels);
    reader.Skip(32 * reader.Int(8));
  }

  private static void _SkipTiming(H266BitReader reader, int sublayers) {
    reader.Skip(64);
    var hasNal = reader.Flag();
    var hasVcl = reader.Flag();
    var hasUnits = false;
    var buffers = 1;
    if (hasNal || hasVcl) {
      reader.Skip(1);
      hasUnits = reader.Flag();
      reader.Skip(hasUnits ? 8 + 8 + 4 : 8);
      buffers = reader.Ue(31, "hrd_cpb_cnt_minus1") + 1;
    }

    for (var i = sublayers > 1 && reader.Flag() ? 0 : sublayers - 1; i < sublayers; ++i) {
      if (reader.Flag() || reader.Flag()) // fixed_pic_rate_general_flag, fixed_pic_rate_within_cvs_flag
        reader.Ue(2047, "elemental_duration_in_tc_minus1");
      else if ((hasNal || hasVcl) && buffers == 1)
        reader.Skip(1);

      for (var j = (hasNal ? buffers : 0) + (hasVcl ? buffers : 0); j > 0; --j) {
        for (var k = hasUnits ? 4 : 2; k > 0; --k)
          reader.Ue();
        reader.Skip(1);
      }
    }
  }
}
