using System;
using System.IO;

namespace FileFormat.Codecs.H266;

internal enum H266SliceType {
  B = 0,
  P = 1,
  I = 2,
}

/// <summary>Which adaptive loop filters apply to a picture or slice, and the sets they come from.</summary>
internal sealed class H266AlfControl {

  internal static H266AlfControl None { get; } = new();

  internal bool IsEnabled;
  internal int[] LumaSets = [];
  internal readonly bool[] HasChroma = new bool[2];
  internal int ChromaSet;
  internal readonly bool[] HasCross = new bool[2];
  internal readonly int[] CrossSets = new int[2];

  internal static H266AlfControl Read(H266BitReader reader, H266Sps sps) {
    if (!reader.Flag())
      return None;

    var control = new H266AlfControl { IsEnabled = true, LumaSets = new int[reader.Int(3)] };
    foreach (ref var set in control.LumaSets.AsSpan())
      set = reader.Int(3);

    if (sps.ChromaFormat != 0) {
      control.HasChroma[0] = reader.Flag();
      control.HasChroma[1] = reader.Flag();
    }

    if (control.HasChroma[0] || control.HasChroma[1])
      control.ChromaSet = reader.Int(3);

    if (!sps.HasCcAlf)
      return control;

    for (var i = 0; i < 2; ++i) {
      control.HasCross[i] = reader.Flag();
      if (control.HasCross[i])
        control.CrossSets[i] = reader.Int(3);
    }

    return control;
  }
}

/// <summary>The weights and offsets of explicit weighted prediction (clause 7.4.9).</summary>
internal sealed class H266Weights {

  private const int _MAXIMUM = 15;

  internal static H266Weights None { get; } = new();

  internal readonly int[] Shifts = new int[2];

  /// <summary>By list and entry, whether luma or chroma have weights of their own.</summary>
  private readonly bool[] _isWeighted = new bool[2 * _MAXIMUM];
  private readonly int[] _weights = new int[2 * _MAXIMUM * 3];
  private readonly int[] _offsets = new int[2 * _MAXIMUM * 3];

  internal bool IsWeighted(int list, int entry) => entry < _MAXIMUM && this._isWeighted[list * _MAXIMUM + entry];
  internal int Weight(int list, int entry, int component) => this._weights[(list * _MAXIMUM + entry) * 3 + component];
  internal int Offset(int list, int entry, int component) => this._offsets[(list * _MAXIMUM + entry) * 3 + component];

  internal static H266Weights Read(H266BitReader reader, H266Pps pps, H266ReferenceLists lists, ReadOnlySpan<int> active) {
    var hasChroma = pps.Sps.ChromaFormat != 0;
    var result = new H266Weights();
    result.Shifts[0] = reader.Ue(7, "luma_log2_weight_denom");
    result.Shifts[1] = result.Shifts[0]
      + (hasChroma ? reader.Se(-result.Shifts[0], 7 - result.Shifts[0], "delta_chroma_log2_weight_denom") : 0);
    for (var i = 0; i < result._weights.Length; ++i)
      result._weights[i] = 1 << result.Shifts[i % 3 == 0 ? 0 : 1];

    Span<bool> flags = stackalloc bool[2 * _MAXIMUM];
    for (var list = 0; list < 2; ++list) {
      var entries = lists.Lists[list].Entries.Length;
      if (list == 1 && (!pps.HasWeightedBiprediction || entries == 0))
        break;

      var count = pps.AreWeightsInPictureHeader ? reader.Ue(Math.Min(_MAXIMUM, entries), "num_weights") : active[list];
      flags.Clear();
      for (var kind = 0; kind < (hasChroma ? 2 : 1); ++kind)
      for (var i = 0; i < count; ++i)
        flags[kind * _MAXIMUM + i] = reader.Flag();

      for (var i = 0; i < count; ++i) {
        var at = list * _MAXIMUM + i;
        result._isWeighted[at] = flags[i] || flags[_MAXIMUM + i];
        if (flags[i]) {
          result._weights[3 * at] += reader.Se(-128, 127, "delta_luma_weight");
          result._offsets[3 * at] = reader.Se(-128, 127, "luma_offset");
        }

        if (!flags[_MAXIMUM + i])
          continue;

        for (var component = 1; component < 3; ++component) {
          var weight = result._weights[3 * at + component] += reader.Se(-128, 127, "delta_chroma_weight");
          var delta = reader.Se(-4 * 128, 4 * 127, "delta_chroma_offset");
          result._offsets[3 * at + component] = H266Math.Clip(128 + delta - ((128 * weight) >> result.Shifts[1]), -128, 127);
        }
      }
    }

    return result;
  }
}

/// <summary>A picture header (clause 7.3.2.8).</summary>
internal sealed class H266PictureHeader {

  internal H266Pps Pps = null!;
  internal H266Sps Sps => this.Pps.Sps;
  internal bool IsReference, IsGradualRefresh, AllowsInter, AllowsIntra = true;
  internal int PocLsb, RecoveryCount;
  internal int PocMsbCycle = -1;
  internal H266AlfControl Alf = H266AlfControl.None;
  internal bool HasLumaMapping, HasChromaScaling, HasScalingLists;
  internal int LumaMappingSet, ScalingListSet;
  internal int[] VerticalBoundaries = [], HorizontalBoundaries = [];
  internal bool IsOutput = true;
  internal H266ReferenceLists Lists = H266ReferenceLists.None;
  internal H266PartitionLimits IntraLuma, IntraChroma, Inter;
  internal int IntraQpDepth, IntraChromaQpDepth, InterQpDepth, InterChromaQpDepth;
  internal bool HasTemporalMvp, IsCollocatedFromFirst = true;
  internal int CollocatedEntry;
  internal bool IsMmvdFullPelOnly, IsSecondMvdZero = true;
  internal bool HasBdof, HasDmvr, HasProf;
  internal H266Weights Weights = H266Weights.None;
  internal int QpDelta;
  internal bool IsJointCbCrNegative;
  internal bool HasLumaSao, HasChromaSao;
  internal bool IsDeblockingDisabled;
  internal H266DeblockingOffsets Deblocking = null!;

  internal int MaxSubblockMergeCandidates
    => this.Sps.HasAffine ? this.Sps.MaxSubblockMergeCandidates : this.Sps.HasSubblockTemporalMvp && this.HasTemporalMvp ? 1 : 0;

  internal static H266PictureHeader Read(H266BitReader reader, Func<int, H266Pps> parameterSet) {
    var header = new H266PictureHeader();
    var isRefresh = reader.Flag();
    header.IsReference = !reader.Flag();
    header.IsGradualRefresh = isRefresh && reader.Flag();
    header.AllowsInter = reader.Flag();
    header.AllowsIntra = !header.AllowsInter || reader.Flag();
    var pps = header.Pps = parameterSet(reader.Ue(63, "ph_pic_parameter_set_id"));
    var sps = pps.Sps;
    header.PocLsb = reader.Int(sps.PocLsbBits);
    if (header.IsGradualRefresh)
      header.RecoveryCount = reader.Ue(1 << sps.PocLsbBits, "ph_recovery_poc_cnt");

    reader.Skip(sps.ExtraPictureHeaderBits);
    if (sps.PocMsbCycleBits > 0 && reader.Flag())
      header.PocMsbCycle = reader.Int(sps.PocMsbCycleBits);

    if (sps.HasAlf && pps.IsAlfInPictureHeader)
      header.Alf = H266AlfControl.Read(reader, sps);

    if (sps.HasLmcs && reader.Flag()) {
      header.HasLumaMapping = true;
      header.LumaMappingSet = reader.Int(2);
      header.HasChromaScaling = sps.ChromaFormat != 0 && reader.Flag();
    }

    if (sps.HasScalingLists && reader.Flag()) {
      header.HasScalingLists = true;
      header.ScalingListSet = reader.Int(3);
    }

    header.VerticalBoundaries = sps.VerticalBoundaries;
    header.HorizontalBoundaries = sps.HorizontalBoundaries;
    if (sps.HasVirtualBoundaries && !sps.HasVirtualBoundariesInSps && reader.Flag()) {
      header.VerticalBoundaries = H266Sps.ReadVirtualBoundaries(reader, pps.Width);
      header.HorizontalBoundaries = H266Sps.ReadVirtualBoundaries(reader, pps.Height);
    }

    if (pps.HasOutputFlag && header.IsReference)
      header.IsOutput = reader.Flag();

    if (pps.AreListsInPictureHeader)
      header.Lists = H266ReferenceLists.Read(reader, sps, pps);

    header._ReadPartitioning(reader, pps, sps);
    if (pps.IsQpDeltaInPictureHeader)
      header.QpDelta = reader.Se(-sps.QpBdOffset - pps.InitialQp, 63 - pps.InitialQp, "ph_qp_delta");

    header.IsJointCbCrNegative = sps.HasJointCbCr && reader.Flag();
    if (sps.HasSao && pps.IsSaoInPictureHeader) {
      header.HasLumaSao = reader.Flag();
      header.HasChromaSao = sps.ChromaFormat != 0 && reader.Flag();
    }

    header.IsDeblockingDisabled = pps.IsDeblockingDisabled;
    header.Deblocking = pps.Deblocking;
    if (pps.IsDeblockingInPictureHeader && reader.Flag())
      (header.IsDeblockingDisabled, header.Deblocking) = ReadDeblocking(reader, pps);

    if (pps.HasPictureHeaderExtension)
      reader.Skip(8 * reader.Ue(256, "ph_extension_length"));

    return header;
  }

  internal static (bool IsDisabled, H266DeblockingOffsets Offsets) ReadDeblocking(H266BitReader reader, H266Pps pps) {
    var isDisabled = !pps.IsDeblockingDisabled && reader.Flag();
    return (isDisabled, isDisabled ? pps.Deblocking : H266DeblockingOffsets.Read(reader, pps.HasChromaToolOffsets));
  }

  private void _ReadPartitioning(H266BitReader reader, H266Pps pps, H266Sps sps) {
    this.IntraLuma = sps.IntraLuma;
    this.IntraChroma = sps.IntraChroma;
    this.Inter = sps.Inter;
    var isOverride = sps.HasPartitionOverride && reader.Flag();
    var smallest = Math.Min(6, sps.CtbLog2);
    if (this.AllowsIntra) {
      if (isOverride) {
        this.IntraLuma = H266PartitionLimits.Read(reader, sps, sps.HasDualTree ? smallest : sps.CtbLog2, sps.IntraLuma);
        if (sps.HasDualTree)
          this.IntraChroma = H266PartitionLimits.Read(reader, sps, smallest, sps.IntraChroma);
      }

      var deepest = 2 * (sps.CtbLog2 - this.IntraLuma.MinQtLog2 + this.IntraLuma.MaxMttDepth);
      if (pps.HasCuQpDelta)
        this.IntraQpDepth = reader.Ue(deepest, "ph_cu_qp_delta_subdiv_intra_slice");
      if (pps.ChromaQpOffsetList.Length > 0)
        this.IntraChromaQpDepth = reader.Ue(deepest, "ph_cu_chroma_qp_offset_subdiv_intra_slice");
    }

    if (!this.AllowsInter)
      return;

    if (isOverride)
      this.Inter = H266PartitionLimits.Read(reader, sps, sps.CtbLog2, sps.Inter);

    var deepestInter = 2 * (sps.CtbLog2 - this.Inter.MinQtLog2 + this.Inter.MaxMttDepth);
    if (pps.HasCuQpDelta)
      this.InterQpDepth = reader.Ue(deepestInter, "ph_cu_qp_delta_subdiv_inter_slice");
    if (pps.ChromaQpOffsetList.Length > 0)
      this.InterChromaQpDepth = reader.Ue(deepestInter, "ph_cu_chroma_qp_offset_subdiv_inter_slice");

    var second = this.Lists.Lists[1].Entries.Length;
    this.HasTemporalMvp = sps.HasTemporalMvp && reader.Flag();
    if (this.HasTemporalMvp && pps.AreListsInPictureHeader) {
      this.IsCollocatedFromFirst = second == 0 || reader.Flag();
      var entries = this.Lists.Lists[this.IsCollocatedFromFirst ? 0 : 1].Entries.Length;
      if (entries > 1)
        this.CollocatedEntry = reader.Ue(entries - 1, "ph_collocated_ref_idx");
    }

    this.IsMmvdFullPelOnly = sps.HasMmvdFullPelOnly && reader.Flag();
    if (!pps.AreListsInPictureHeader || second > 0) {
      this.IsSecondMvdZero = reader.Flag();
      this.HasBdof = sps.HasBdofControl ? !reader.Flag() : sps.HasBdof;
      this.HasDmvr = sps.HasDmvrControl ? !reader.Flag() : sps.HasDmvr;
    }

    this.HasProf = sps.HasProfControl ? !reader.Flag() : sps.HasProf;
    if (pps.AreWeightsInPictureHeader)
      this.Weights = H266Weights.Read(reader, pps, this.Lists, [0, 0]);
  }
}

/// <summary>A slice header (clause 7.3.7).</summary>
internal sealed class H266SliceHeader {

  internal H266PictureHeader Picture = null!;
  internal bool HasPictureHeader;
  internal int Subpicture;

  /// <summary>The addresses of the coding tree blocks of the slice, in decoding order.</summary>
  internal int[] Ctbs = [];
  internal H266SliceType Type = H266SliceType.I;
  internal bool IsNoOutputOfPriorPictures;
  internal H266AlfControl Alf = H266AlfControl.None;
  internal bool HasLumaMapping, HasScalingLists;
  internal H266ReferenceLists Lists = H266ReferenceLists.None;
  internal readonly int[] ActiveReferences = new int[2];
  internal bool IsCabacInitSwapped;
  internal bool IsCollocatedFromFirst = true;
  internal int CollocatedEntry;
  internal H266Weights Weights = H266Weights.None;
  internal int Qp;
  internal readonly int[] ChromaQpOffsets = new int[3];
  internal bool HasCuChromaQpOffset;
  internal bool HasLumaSao, HasChromaSao;
  internal bool IsDeblockingDisabled;
  internal H266DeblockingOffsets Deblocking = null!;
  internal bool HasDependentQuantization, HasSignHiding, IsTsResidualDisabled, IsLastReversed;
  internal int TsRiceParameter = 1;

  /// <summary>Where the slice data begins in the unescaped payload.</summary>
  internal int DataOffset;

  internal bool IsIntra => this.Type == H266SliceType.I;

  internal static H266SliceHeader Read(H266NalUnit unit, H266PictureHeader? current, Func<int, H266Pps> parameterSet) {
    var reader = new H266BitReader(unit.Payload);
    var slice = new H266SliceHeader { HasPictureHeader = reader.Flag() };
    var picture = slice.Picture = slice.HasPictureHeader
      ? H266PictureHeader.Read(reader, parameterSet)
      : current ?? throw new InvalidDataException("An H.266 slice has no picture header.");
    var pps = picture.Pps;
    var sps = picture.Sps;
    slice._ReadAddress(reader, pps, sps);
    if (picture.AllowsInter)
      slice.Type = (H266SliceType)reader.Ue(2, "sh_slice_type");

    if (unit.IsIrap || unit.Type == H266NalUnitType.Gdr)
      slice.IsNoOutputOfPriorPictures = reader.Flag();

    if (sps.HasAlf)
      slice.Alf = pps.IsAlfInPictureHeader ? picture.Alf : H266AlfControl.Read(reader, sps);

    slice.HasLumaMapping = picture.HasLumaMapping && (slice.HasPictureHeader || reader.Flag());
    slice.HasScalingLists = picture.HasScalingLists && (slice.HasPictureHeader || reader.Flag());
    slice._ReadReferences(reader, unit, picture, pps, sps);

    slice.Qp = pps.InitialQp + (pps.IsQpDeltaInPictureHeader
      ? picture.QpDelta
      : reader.Se(-sps.QpBdOffset - pps.InitialQp, 63 - pps.InitialQp, "sh_qp_delta"));
    if (pps.HasSliceChromaQpOffsets)
      for (var i = 0; i < (sps.HasJointCbCr ? 3 : 2); ++i)
        slice.ChromaQpOffsets[i] = reader.Se(-12, 12, "sh_chroma_qp_offset");

    slice.HasCuChromaQpOffset = pps.ChromaQpOffsetList.Length > 0 && reader.Flag();
    if (sps.HasSao && !pps.IsSaoInPictureHeader) {
      slice.HasLumaSao = reader.Flag();
      slice.HasChromaSao = sps.ChromaFormat != 0 && reader.Flag();
    } else {
      slice.HasLumaSao = picture.HasLumaSao;
      slice.HasChromaSao = picture.HasChromaSao;
    }

    slice.IsDeblockingDisabled = picture.IsDeblockingDisabled;
    slice.Deblocking = picture.Deblocking;
    if (pps.HasDeblockingOverride && !pps.IsDeblockingInPictureHeader && reader.Flag())
      (slice.IsDeblockingDisabled, slice.Deblocking) = H266PictureHeader.ReadDeblocking(reader, pps);

    slice.HasDependentQuantization = sps.HasDependentQuantization && reader.Flag();
    slice.HasSignHiding = sps.HasSignHiding && !slice.HasDependentQuantization && reader.Flag();
    slice.IsTsResidualDisabled
      = sps.HasTransformSkip && !slice.HasDependentQuantization && !slice.HasSignHiding && reader.Flag();
    if (!slice.IsTsResidualDisabled && sps.HasTsRiceInSlice)
      slice.TsRiceParameter = reader.Int(3) + 1;

    slice.IsLastReversed = sps.HasReverseLast && reader.Flag();
    if (pps.HasSliceHeaderExtension)
      reader.Skip(8 * reader.Ue(256, "sh_slice_header_extension_length"));

    if (sps.HasEntryPoints)
      slice._SkipEntryPoints(reader, pps, sps);

    // byte_alignment(): a one and zeros up to the next byte.
    reader.Skip(1);
    reader.Align();
    slice.DataOffset = reader.Position >> 3;
    return slice;
  }

  private void _ReadAddress(H266BitReader reader, H266Pps pps, H266Sps sps) {
    if (sps.HasSubpictures) {
      var id = reader.Int(sps.SubpictureIdBits);
      this.Subpicture = Array.IndexOf(pps.SubpictureIds, id);
      if (this.Subpicture < 0)
        throw new InvalidDataException($"An H.266 slice belongs to subpicture {id}, which the picture does not have.");
    }

    var count = pps.HasRectangularSlices ? pps.SliceCountOfSubpicture[this.Subpicture] : pps.TileCount;
    var address = count > 1 ? reader.Int(H266Math.CeilLog2(count)) : 0;
    if (address >= count)
      throw new InvalidDataException($"An H.266 slice has the address {address}, but there are only {count} here.");

    reader.Skip(sps.ExtraSliceHeaderBits);
    if (pps.HasRectangularSlices) {
      for (var i = 0; i < this.Subpicture; ++i)
        address += pps.SliceCountOfSubpicture[i];

      this.Ctbs = address < pps.Slices.Length
        ? pps.Slices[address]
        : throw new InvalidDataException($"An H.266 picture has no slice {address}.");
      return;
    }

    var tiles = count - address > 1 ? reader.Ue(count - 1 - address, "sh_num_tiles_in_slice_minus1") + 1 : 1;
    this.Ctbs = tiles == 1 ? pps.Slices[address] : [.. System.Linq.Enumerable.SelectMany(pps.Slices[address..(address + tiles)], s => s)];
  }

  private void _ReadReferences(H266BitReader reader, H266NalUnit unit, H266PictureHeader picture, H266Pps pps, H266Sps sps) {
    this.Lists = pps.AreListsInPictureHeader ? picture.Lists
      : !unit.IsIdr || sps.HasIdrReferenceLists ? H266ReferenceLists.Read(reader, sps, pps)
      : H266ReferenceLists.None;
    if (this.IsIntra)
      return;

    var lists = this.Type == H266SliceType.B ? 2 : 1;
    var first = this.Lists.Lists[0].Entries.Length;
    var second = this.Lists.Lists[1].Entries.Length;
    var canOverride = first > 1 || (lists == 2 && second > 1);
    var isOverride = canOverride && reader.Flag();
    for (var i = 0; i < lists; ++i) {
      var entries = i == 0 ? first : second;
      this.ActiveReferences[i] = !canOverride ? 1
        : !isOverride ? Math.Min(entries, pps.DefaultActiveReferences[i])
        : entries > 1 ? reader.Ue(14, "sh_num_ref_idx_active_minus1") + 1 : 1;
      if (this.ActiveReferences[i] == 0 || this.ActiveReferences[i] > entries)
        throw new InvalidDataException(
          $"An H.266 slice refers to {this.ActiveReferences[i]} pictures of a list of {entries}.");
    }

    this.IsCabacInitSwapped = pps.HasCabacInitFlag && reader.Flag();
    if (picture.HasTemporalMvp) {
      if (pps.AreListsInPictureHeader) {
        this.IsCollocatedFromFirst = lists == 1 || picture.IsCollocatedFromFirst;
        this.CollocatedEntry = picture.CollocatedEntry;
      } else {
        this.IsCollocatedFromFirst = lists == 1 || reader.Flag();
        var active = this.ActiveReferences[this.IsCollocatedFromFirst ? 0 : 1];
        if (active > 1)
          this.CollocatedEntry = reader.Ue(active - 1, "sh_collocated_ref_idx");
      }
    }

    if (pps.AreWeightsInPictureHeader)
      this.Weights = picture.Weights;
    else if (this.Type == H266SliceType.P ? pps.HasWeightedPrediction : pps.HasWeightedBiprediction)
      this.Weights = H266Weights.Read(reader, pps, this.Lists, this.ActiveReferences);
  }

  private void _SkipEntryPoints(H266BitReader reader, H266Pps pps, H266Sps sps) {
    var count = 0;
    for (var i = 1; i < this.Ctbs.Length; ++i) {
      var (previousY, previousX) = Math.DivRem(this.Ctbs[i - 1], pps.WidthInCtbs);
      var (y, x) = Math.DivRem(this.Ctbs[i], pps.WidthInCtbs);
      if (pps.RowOf[y] != pps.RowOf[previousY] || pps.ColumnOf[x] != pps.ColumnOf[previousX] || (y != previousY && sps.HasWavefront))
        ++count;
    }

    // The substreams follow one another, so where each begins shows while decoding.
    if (count == 0)
      return;

    var bits = reader.Ue(31, "sh_entry_offset_len_minus1") + 1;
    for (var i = 0; i < count; ++i)
      reader.Skip(bits);
  }
}
