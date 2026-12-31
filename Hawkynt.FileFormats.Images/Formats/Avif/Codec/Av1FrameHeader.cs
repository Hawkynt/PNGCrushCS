using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Avif.Codec;

internal enum Av1FrameType { Key = 0, Inter = 1, IntraOnly = 2, Switch = 3 }
internal enum Av1InterpolationFilter { EightTap = 0, EightTapSmooth = 1, EightTapSharp = 2, Bilinear = 3, Switchable = 4 }
internal enum Av1TxMode { Only4x4 = 0, Largest = 1, Select = 2 }

/// <summary>Parsed AV1 uncompressed frame header (AV1 specification 5.9).</summary>
internal sealed class Av1FrameHeader {

  /// <summary>Pictures beyond this many luma samples are refused before anything is allocated.</summary>
  private const long _MAX_SAMPLES = 1L << 28;

  private const int _ALL_FRAMES = 0xFF;

  private static ReadOnlySpan<byte> _SegmentFeatureBits => [8, 6, 6, 6, 6, 3, 0, 0];
  private static ReadOnlySpan<byte> _SegmentFeatureMaximum => [255, 63, 63, 63, 63, 7, 0, 0];

  public Av1FrameType FrameType { get; private set; }
  public bool ShowExistingFrame { get; private set; }

  /// <summary>Reference slot shown when <see cref="ShowExistingFrame"/> is set.</summary>
  public int FrameToShow { get; private set; }

  public bool ShowFrame { get; private set; }
  public bool ShowableFrame { get; private set; }
  public bool ErrorResilientMode { get; private set; }
  public bool DisableCdfUpdate { get; private set; }
  public bool DisableFrameEndUpdateCdf { get; private set; }
  public bool AllowScreenContentTools { get; private set; }
  public bool ForceIntegerMv { get; private set; }
  public int CurrentFrameId { get; private set; }
  public int OrderHint { get; init; }

  /// <summary>Order hint of each reference frame, indexed by ref_frame.</summary>
  public int[] OrderHints { get; } = new int[Av1Constants.NumRefFrames];

  /// <summary>Whether each reference frame follows this one in output order, indexed by ref_frame.</summary>
  public bool[] RefFrameSignBias { get; } = new bool[Av1Constants.NumRefFrames];

  public int PrimaryRefFrame { get; private set; } = Av1Constants.PrimaryRefNone;
  public int RefreshFrameFlags { get; private set; }

  /// <summary>Reference slot behind LAST_FRAME up to ALTREF_FRAME.</summary>
  public int[] RefFrameIndices { get; } = new int[Av1Constants.RefsPerFrame];

  /// <summary>Slots whose frame an error resilient header declares with another order hint than the one
  /// stored, as (slot, order hint): those frames were lost.</summary>
  public List<(int Slot, int OrderHint)> LostReferences { get; } = [];

  /// <summary>Coded frame width, after a super-resolution downscale.</summary>
  public int FrameWidth { get; private set; }

  public int FrameHeight { get; private set; }

  /// <summary>Frame width before any super-resolution downscale, which is also the output width.</summary>
  public int UpscaledWidth { get; private set; }

  public bool UseSuperRes { get; private set; }
  public int SuperResDenom { get; private set; } = Av1Constants.SuperResNumerator;
  public int RenderWidth { get; private set; }
  public int RenderHeight { get; private set; }

  /// <summary>Width of the frame in 4x4 units, always even.</summary>
  public int MiCols => 2 * ((this.FrameWidth + 7) >> 3);

  /// <summary>Height of the frame in 4x4 units, always even.</summary>
  public int MiRows => 2 * ((this.FrameHeight + 7) >> 3);

  public int TileCols { get; private set; } = 1;
  public int TileRows { get; private set; } = 1;
  public int TileColsLog2 { get; private set; }
  public int TileRowsLog2 { get; private set; }

  /// <summary>First 4x4 column of each tile column, and the end of the last one.</summary>
  public int[] MiColStarts { get; private set; } = [];

  /// <summary>First 4x4 row of each tile row, and the end of the last one.</summary>
  public int[] MiRowStarts { get; private set; } = [];

  /// <summary>Tile whose final probabilities the frame keeps.</summary>
  public int ContextUpdateTileId { get; private set; }

  public int TileSizeBytes { get; private set; } = 4;
  public int BaseQIndex { get; private set; }
  public int DeltaQYDc { get; private set; }
  public int DeltaQUDc { get; private set; }
  public int DeltaQUAc { get; private set; }
  public int DeltaQVDc { get; private set; }
  public int DeltaQVAc { get; private set; }
  public bool UsingQMatrix { get; private set; }
  public int QmY { get; private set; }
  public int QmU { get; private set; }
  public int QmV { get; private set; }

  public bool SegmentationEnabled { get; private set; }
  public bool SegmentationUpdateMap { get; private set; }
  public bool SegmentationTemporalUpdate { get; private set; }

  /// <summary>Whether a feature is active, [segment * 8 + feature].</summary>
  public bool[] SegmentFeatureEnabled { get; private set; } = new bool[Av1Constants.MaxSegments * Av1Constants.SegmentFeatures];

  /// <summary>Value of a feature, [segment * 8 + feature].</summary>
  public short[] SegmentFeatureData { get; private set; } = new short[Av1Constants.MaxSegments * Av1Constants.SegmentFeatures];

  public bool SegIdPreSkip { get; private set; }
  public int LastActiveSegId { get; private set; }

  /// <summary>Whether each segment is coded without loss.</summary>
  public bool[] LosslessArray { get; } = new bool[Av1Constants.MaxSegments];

  public bool DeltaQPresent { get; private set; }
  public int DeltaQRes { get; private set; }
  public bool DeltaLfPresent { get; private set; }
  public int DeltaLfRes { get; private set; }
  public bool DeltaLfMulti { get; private set; }
  public int[] LoopFilterLevel { get; } = [0, 0, 0, 0];
  public int LoopFilterSharpness { get; private set; }
  public bool LoopFilterDeltaEnabled { get; private set; } = true;
  public int[] LoopFilterRefDeltas { get; private set; } = [1, 0, 0, 0, -1, 0, -1, -1];
  public int[] LoopFilterModeDeltas { get; private set; } = [0, 0];
  public int CdefDamping { get; private set; } = 3;
  public int CdefBits { get; private set; }
  public int[] CdefYPriStrength { get; } = new int[8];
  public int[] CdefYSecStrength { get; } = new int[8];
  public int[] CdefUvPriStrength { get; } = new int[8];
  public int[] CdefUvSecStrength { get; } = new int[8];

  /// <summary>Loop restoration type of each plane.</summary>
  public Av1RestorationType[] LrType { get; } = new Av1RestorationType[3];

  /// <summary>Loop-restoration unit size per plane, in that plane's samples (AV1 5.9.20).</summary>
  public int[] LoopRestorationSize { get; } = [0, 0, 0];

  /// <summary>Whether any plane is loop restored.</summary>
  public bool UsesLr { get; private set; }

  /// <summary>Whether every coded block in the frame is lossless (AV1 5.9.2 CodedLossless).</summary>
  public bool CodedLossless { get; private set; }

  /// <summary>CodedLossless without super-resolution in play (AV1 5.9.2 AllLossless).</summary>
  public bool AllLossless { get; private set; }

  public Av1TxMode TxMode { get; private set; }
  public bool ReferenceSelect { get; private set; }
  public bool SkipModePresent { get; private set; }

  /// <summary>The two references skip mode predicts from.</summary>
  public int[] SkipModeFrame { get; } = [0, 0];

  public bool AllowHighPrecisionMv { get; private set; }
  public bool IsMotionModeSwitchable { get; private set; }
  public Av1InterpolationFilter InterpolationFilter { get; private set; }
  public bool UseRefFrameMvs { get; private set; }
  public bool AllowWarpedMotion { get; private set; }
  public bool ReducedTxSet { get; private set; }
  public bool AllowIntraBc { get; private set; }

  /// <summary>Global motion model type of each reference frame.</summary>
  public Av1WarpType[] GmType { get; } = new Av1WarpType[Av1Constants.NumRefFrames];

  /// <summary>Global motion parameters, [ref_frame * 6 + i].</summary>
  public int[] GmParams { get; private set; } = _IdentityMotion();

  /// <summary>Film grain of the frame, or <c>null</c> when none is applied.</summary>
  public Av1FilmGrainParams? FilmGrain { get; private set; }

  public int TileDataOffset { get; private set; }

  public bool IsIntraFrame => this.FrameType is Av1FrameType.Key or Av1FrameType.IntraOnly;

  /// <summary>AV1 7.12.2 get_qindex() without the per-block delta.</summary>
  public int SegmentQIndex(int segmentId) => this.SegmentQIndex(segmentId, this.BaseQIndex);

  /// <summary>AV1 7.12.2 get_qindex() for a block whose own quantiser index is
  /// <paramref name="blockQIndex"/>.</summary>
  public int SegmentQIndex(int segmentId, int blockQIndex) => this.HasSegmentFeature(segmentId, Av1Constants.SegmentAltQ)
    ? Math.Clamp(blockQIndex + this.SegmentFeatureData[segmentId * Av1Constants.SegmentFeatures], 0, 255)
    : blockQIndex;

  /// <summary>AV1 5.11.13 seg_feature_active_idx().</summary>
  public bool HasSegmentFeature(int segmentId, int feature) =>
    this.SegmentationEnabled && this.SegmentFeatureEnabled[segmentId * Av1Constants.SegmentFeatures + feature];

  /// <summary>A header for a frame that never arrived: only its size and order hint are known.</summary>
  public static Av1FrameHeader ForLostFrame(Av1SequenceHeader seq, int orderHint) {
    var fh = new Av1FrameHeader { OrderHint = orderHint, FrameType = Av1FrameType.IntraOnly };
    fh._SetSize(seq.MaxFrameWidth, seq.MaxFrameHeight);
    fh.RenderWidth = fh.UpscaledWidth;
    fh.RenderHeight = fh.FrameHeight;
    return fh;
  }

  /// <summary>Parses the header of a frame that refers to no other one.</summary>
  public static Av1FrameHeader Parse(byte[] data, int offset, int length, Av1SequenceHeader seq) =>
    Parse(data, offset, length, seq, new Av1ReferenceFrame?[Av1Constants.NumRefFrames], 0, 0);

  /// <summary>Parses a frame header against the frames held in the reference slots.</summary>
  public static Av1FrameHeader Parse(
    byte[] data, int offset, int length, Av1SequenceHeader seq,
    Av1ReferenceFrame?[] references, int temporalId, int spatialId
  ) {
    var reader = new Av1BitReader(data, offset, length);
    var showExisting = false;
    var type = Av1FrameType.Key;
    var show = true;
    var showable = false;
    var errorResilient = true;
    if (!seq.ReducedStillPictureHeader) {
      showExisting = reader.ReadBool();
      if (showExisting) {
        var shown = (int)reader.ReadBits(3);
        if (seq.DecoderModelInfoPresent && !seq.EqualPictureInterval)
          reader.ReadBits(seq.FramePresentationTimeLength);
        if (seq.FrameIdNumbersPresent)
          reader.ReadBits(seq.AdditionalFrameIdLength + seq.DeltaFrameIdLength);
        return new() { ShowExistingFrame = true, FrameToShow = shown };
      }

      type = (Av1FrameType)reader.ReadBits(2);
      show = reader.ReadBool();
      if (show && seq.DecoderModelInfoPresent && !seq.EqualPictureInterval)
        reader.ReadBits(seq.FramePresentationTimeLength); // temporal_point_info()

      showable = show ? type != Av1FrameType.Key : reader.ReadBool();
      errorResilient = type == Av1FrameType.Switch || (type == Av1FrameType.Key && show) || reader.ReadBool();
    }

    var isIntra = type is Av1FrameType.Key or Av1FrameType.IntraOnly;
    var disableCdfUpdate = reader.ReadBool();
    var allowScreenContent = seq.SeqForceScreenContentTools == 2 ? reader.ReadBool() : seq.SeqForceScreenContentTools != 0;
    var forceIntegerMv = allowScreenContent && (seq.SeqForceIntegerMv == 2 ? reader.ReadBool() : seq.SeqForceIntegerMv != 0);

    var idLength = seq.AdditionalFrameIdLength + seq.DeltaFrameIdLength;
    var frameId = seq.FrameIdNumbersPresent ? (int)reader.ReadBits(idLength) : 0;
    var sizeOverride = type == Av1FrameType.Switch || (!seq.ReducedStillPictureHeader && reader.ReadBool());

    var fh = new Av1FrameHeader {
      OrderHint = (int)reader.ReadBits(seq.OrderHintBits),
      FrameType = type,
      ShowFrame = show,
      ShowableFrame = showable,
      ErrorResilientMode = errorResilient,
      DisableCdfUpdate = disableCdfUpdate,
      AllowScreenContentTools = allowScreenContent,
      ForceIntegerMv = forceIntegerMv || isIntra,
      CurrentFrameId = frameId,
    };

    if (!isIntra && !errorResilient)
      fh.PrimaryRefFrame = (int)reader.ReadBits(3);

    if (seq.DecoderModelInfoPresent && reader.ReadBool())
      for (var i = 0; i < seq.OperatingPointsCount; ++i) {
        if (!seq.DecoderModelPresentForOperatingPoint[i])
          continue;

        var point = seq.OperatingPointIdc[i];
        if (point == 0 || (((point >> temporalId) & 1) != 0 && ((point >> (spatialId + 8)) & 1) != 0))
          reader.ReadBits(seq.BufferRemovalTimeLength);
      }

    fh.RefreshFrameFlags = type == Av1FrameType.Switch || (type == Av1FrameType.Key && show)
      ? _ALL_FRAMES
      : (int)reader.ReadBits(8);

    var hints = new int[Av1Constants.NumRefFrames];
    for (var i = 0; i < hints.Length; ++i)
      hints[i] = references[i]?.Header.OrderHint ?? 0;
    if ((!isIntra || fh.RefreshFrameFlags != _ALL_FRAMES) && errorResilient && seq.EnableOrderHint)
      for (var i = 0; i < hints.Length; ++i) {
        var hint = (int)reader.ReadBits(seq.OrderHintBits);
        if (hint == hints[i] && references[i] != null)
          continue;

        hints[i] = hint;
        fh.LostReferences.Add((i, hint));
      }

    if (isIntra) {
      _ParseFrameSize(reader, seq, fh, sizeOverride);
      _ParseRenderSize(reader, fh);
      if (allowScreenContent && fh.UpscaledWidth == fh.FrameWidth)
        fh.AllowIntraBc = reader.ReadBool();
    } else
      _ParseReferences(reader, seq, fh, references, hints, sizeOverride, idLength);

    fh.DisableFrameEndUpdateCdf = seq.ReducedStillPictureHeader || disableCdfUpdate || reader.ReadBool();

    // AV1 setup_past_independence() or load_previous().
    var previous = fh._PrimaryReference(references);
    var previousMotion = _IdentityMotion();
    if (previous != null) {
      previousMotion = previous.Header.GmParams;
      fh.LoopFilterRefDeltas = [.. previous.Header.LoopFilterRefDeltas];
      fh.LoopFilterModeDeltas = [.. previous.Header.LoopFilterModeDeltas];
      fh.SegmentFeatureEnabled = [.. previous.Header.SegmentFeatureEnabled];
      fh.SegmentFeatureData = [.. previous.Header.SegmentFeatureData];
    }

    _ParseTileInfo(reader, seq, fh);
    _ParseQuantizationParams(reader, seq, fh);
    _ParseSegmentationParams(reader, fh);
    _ParseDeltaParams(reader, fh);

    // AV1 5.9.2: whether the frame is lossless decides whether the loop filter, CDEF and loop
    // restoration are signalled at all, so it has to be settled before those are parsed.
    var noDelta = fh is { DeltaQYDc: 0, DeltaQUAc: 0, DeltaQUDc: 0, DeltaQVAc: 0, DeltaQVDc: 0 };
    fh.CodedLossless = true;
    for (var i = 0; i < fh.LosslessArray.Length; ++i) {
      fh.LosslessArray[i] = noDelta && fh.SegmentQIndex(i) == 0;
      fh.CodedLossless &= fh.LosslessArray[i];
    }

    fh.AllLossless = fh.CodedLossless && fh.FrameWidth == fh.UpscaledWidth;

    _ParseLoopFilterParams(reader, seq, fh);
    _ParseCdefParams(reader, seq, fh);
    _ParseLrParams(reader, seq, fh);
    fh.TxMode = fh.CodedLossless ? Av1TxMode.Only4x4 : reader.ReadBool() ? Av1TxMode.Select : Av1TxMode.Largest;
    fh.ReferenceSelect = !isIntra && reader.ReadBool();
    if (fh._FindSkipModeFrames(seq, hints))
      fh.SkipModePresent = reader.ReadBool();

    fh.AllowWarpedMotion = !isIntra && !errorResilient && seq.EnableWarpedMotion && reader.ReadBool();
    fh.ReducedTxSet = reader.ReadBool();
    if (!isIntra)
      _ParseGlobalMotion(reader, fh, previousMotion);
    if (seq.FilmGrainParamsPresent && (show || showable))
      fh.FilmGrain = _ParseFilmGrain(reader, seq, fh, references);

    reader.ByteAlign();

    // Relative to the OBU payload, because that is what the caller has a pointer to.
    fh.TileDataOffset = reader.ByteOffset - offset;
    return fh;
  }

  /// <summary>The frame probabilities, segmentation and motion parameters continue from, if any.</summary>
  private Av1ReferenceFrame? _PrimaryReference(Av1ReferenceFrame?[] references) => this.PrimaryRefFrame == Av1Constants.PrimaryRefNone
    ? null
    : references[this.RefFrameIndices[this.PrimaryRefFrame]] ?? throw new InvalidDataException("AV1: the primary reference frame is missing.");

  private static int[] _IdentityMotion() {
    var result = new int[Av1Constants.NumRefFrames * 6];
    for (var i = 2; i < result.Length; i += 3)
      result[i] = 1 << Av1Constants.WarpedModelPrecBits;
    return result;
  }

  private static void _ParseReferences(
    Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh, Av1ReferenceFrame?[] references,
    int[] hints, bool sizeOverride, int idLength
  ) {
    var shortSignaling = seq.EnableOrderHint && reader.ReadBool();
    if (shortSignaling) {
      var last = (int)reader.ReadBits(3);
      var golden = (int)reader.ReadBits(3);
      fh._SetFrameRefs(seq, hints, last, golden);
    }

    for (var i = 0; i < Av1Constants.RefsPerFrame; ++i) {
      if (!shortSignaling)
        fh.RefFrameIndices[i] = (int)reader.ReadBits(3);
      if (seq.FrameIdNumbersPresent)
        reader.ReadBits(seq.DeltaFrameIdLength);
    }

    var found = false;
    if (sizeOverride && !fh.ErrorResilientMode)
      for (var i = 0; i < Av1Constants.RefsPerFrame && !found; ++i) {
        found = reader.ReadBool();
        if (!found)
          continue;

        var source = references[fh.RefFrameIndices[i]]?.Header
          ?? throw new InvalidDataException("AV1: the frame takes its size from a missing reference.");
        fh.RenderWidth = source.RenderWidth;
        fh.RenderHeight = source.RenderHeight;
        _ParseSuperRes(reader, seq, fh, source.UpscaledWidth, source.FrameHeight);
      }

    if (!found) {
      _ParseFrameSize(reader, seq, fh, sizeOverride);
      _ParseRenderSize(reader, fh);
    }

    fh.AllowHighPrecisionMv = !fh.ForceIntegerMv && reader.ReadBool();
    fh.InterpolationFilter = reader.ReadBool() ? Av1InterpolationFilter.Switchable : (Av1InterpolationFilter)reader.ReadBits(2);
    fh.IsMotionModeSwitchable = reader.ReadBool();
    fh.UseRefFrameMvs = !fh.ErrorResilientMode && seq.EnableRefFrameMvs && reader.ReadBool();

    for (var i = 0; i < Av1Constants.RefsPerFrame; ++i) {
      var hint = hints[fh.RefFrameIndices[i]];
      fh.OrderHints[Av1Constants.LastFrame + i] = hint;
      fh.RefFrameSignBias[Av1Constants.LastFrame + i] = seq.RelativeDistance(hint, fh.OrderHint) > 0;
    }
  }

  /// <summary>AV1 7.8 set_frame_refs(): derives the seven references from the last and the golden one
  /// by output order.</summary>
  private void _SetFrameRefs(Av1SequenceHeader seq, int[] hints, int last, int golden) {
    var indices = this.RefFrameIndices;
    Array.Fill(indices, -1);
    indices[Av1Constants.LastFrame - 1] = last;
    indices[Av1Constants.GoldenFrame - 1] = golden;

    Span<bool> used = stackalloc bool[Av1Constants.NumRefFrames];
    used.Clear();
    used[last] = true;
    used[golden] = true;
    Span<int> distance = stackalloc int[Av1Constants.NumRefFrames];
    for (var i = 0; i < distance.Length; ++i)
      distance[i] = seq.RelativeDistance(hints[i], this.OrderHint);

    // Backward references: the farthest becomes ALTREF, the nearest two BWDREF and ALTREF2.
    _Take(indices, used, Av1Constants.AltRefFrame, _Find(distance, used, true, true));
    _Take(indices, used, Av1Constants.BwdRefFrame, _Find(distance, used, true, false));
    _Take(indices, used, Av1Constants.AltRef2Frame, _Find(distance, used, true, false));

    // The rest are forward references, nearest first.
    foreach (var frame in (ReadOnlySpan<int>)[
      Av1Constants.Last2Frame, Av1Constants.Last3Frame, Av1Constants.BwdRefFrame, Av1Constants.AltRef2Frame, Av1Constants.AltRefFrame])
      if (indices[frame - 1] < 0)
        _Take(indices, used, frame, _Find(distance, used, false, true));

    var earliest = 0;
    for (var i = 1; i < distance.Length; ++i)
      if (distance[i] < distance[earliest])
        earliest = i;
    for (var i = 0; i < indices.Length; ++i)
      if (indices[i] < 0)
        indices[i] = earliest;

    static void _Take(int[] indices, Span<bool> used, int frame, int slot) {
      if (slot < 0)
        return;
      indices[frame - 1] = slot;
      used[slot] = true;
    }

    static int _Find(ReadOnlySpan<int> distance, ReadOnlySpan<bool> used, bool backward, bool latest) {
      var result = -1;
      for (var i = 0; i < distance.Length; ++i)
        if (!used[i] && distance[i] >= 0 == backward
            && (result < 0 || (latest ? distance[i] >= distance[result] : distance[i] < distance[result])))
          result = i;
      return result;
    }
  }

  private static void _ParseFrameSize(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh, bool sizeOverride) {
    var width = sizeOverride ? (int)reader.ReadBits(seq.FrameWidthBits) + 1 : seq.MaxFrameWidth;
    var height = sizeOverride ? (int)reader.ReadBits(seq.FrameHeightBits) + 1 : seq.MaxFrameHeight;
    _ParseSuperRes(reader, seq, fh, width, height);
  }

  private static void _ParseSuperRes(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh, int width, int height) {
    fh.UseSuperRes = seq.EnableSuperRes && reader.ReadBool();
    if (fh.UseSuperRes)
      fh.SuperResDenom = (int)reader.ReadBits(3) + 9;
    fh._SetSize(width, height);
  }

  private void _SetSize(int width, int height) {
    if ((long)width * height > _MAX_SAMPLES)
      throw new NotSupportedException($"AV1: a picture of {width}x{height} is larger than this decoder accepts.");

    this.UpscaledWidth = width;
    this.FrameWidth = (width * Av1Constants.SuperResNumerator + this.SuperResDenom / 2) / this.SuperResDenom;
    this.FrameHeight = height;
  }

  private static void _ParseRenderSize(Av1BitReader reader, Av1FrameHeader fh) {
    if (reader.ReadBool()) {
      fh.RenderWidth = (int)reader.ReadBits(16) + 1;
      fh.RenderHeight = (int)reader.ReadBits(16) + 1;
    } else {
      fh.RenderWidth = fh.UpscaledWidth;
      fh.RenderHeight = fh.FrameHeight;
    }
  }

  private static void _ParseTileInfo(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh) {
    var sbShift = seq.Use128x128Superblock ? 5 : 4;
    var sbSizeLog2 = sbShift + 2;
    var sbCols = (fh.MiCols + (1 << sbShift) - 1) >> sbShift;
    var sbRows = (fh.MiRows + (1 << sbShift) - 1) >> sbShift;
    var maxTileWidthSb = Av1Constants.MaxTileWidth >> sbSizeLog2;
    var maxTileAreaSb = Av1Constants.MaxTileArea >> (2 * sbSizeLog2);
    var minLog2TileCols = _TileLog2(maxTileWidthSb, sbCols);
    var maxLog2TileCols = _TileLog2(1, Math.Min(sbCols, Av1Constants.MaxTileCols));
    var maxLog2TileRows = _TileLog2(1, Math.Min(sbRows, Av1Constants.MaxTileRows));
    var minLog2Tiles = Math.Max(minLog2TileCols, _TileLog2(maxTileAreaSb, sbRows * sbCols));

    if (reader.ReadBool()) {
      fh.TileColsLog2 = _ReadIncrements(minLog2TileCols, maxLog2TileCols);
      fh.MiColStarts = _UniformStarts(sbCols, fh.TileColsLog2, sbShift, fh.MiCols);
      fh.TileRowsLog2 = _ReadIncrements(Math.Max(minLog2Tiles - fh.TileColsLog2, 0), maxLog2TileRows);
      fh.MiRowStarts = _UniformStarts(sbRows, fh.TileRowsLog2, sbShift, fh.MiRows);
    } else {
      fh.MiColStarts = _CodedStarts(sbCols, maxTileWidthSb, fh.MiCols, out var widest);
      fh.TileColsLog2 = _TileLog2(1, fh.MiColStarts.Length - 1);

      // AV1 5.9.15: once the column layout is known the area budget is recomputed from it.
      var area = minLog2Tiles > 0 ? (sbRows * sbCols) >> (minLog2Tiles + 1) : sbRows * sbCols;
      fh.MiRowStarts = _CodedStarts(sbRows, Math.Max(area / widest, 1), fh.MiRows, out _);
      fh.TileRowsLog2 = _TileLog2(1, fh.MiRowStarts.Length - 1);
    }

    fh.TileCols = fh.MiColStarts.Length - 1;
    fh.TileRows = fh.MiRowStarts.Length - 1;
    if (fh.TileCols > Av1Constants.MaxTileCols || fh.TileRows > Av1Constants.MaxTileRows)
      throw new InvalidDataException($"AV1: {fh.TileCols}x{fh.TileRows} tiles are more than the format allows.");

    if (fh.TileColsLog2 > 0 || fh.TileRowsLog2 > 0) {
      fh.ContextUpdateTileId = (int)reader.ReadBits(fh.TileColsLog2 + fh.TileRowsLog2);
      fh.TileSizeBytes = (int)reader.ReadBits(2) + 1;
      if (fh.ContextUpdateTileId >= fh.TileCols * fh.TileRows)
        throw new InvalidDataException("AV1: the frame keeps the probabilities of a tile it does not have.");
    }

    return;

    int _ReadIncrements(int value, int maximum) {
      while (value < maximum && reader.ReadBool())
        ++value;
      return value;
    }

    static int[] _UniformStarts(int superblocks, int log2, int sbShift, int end) {
      var step = (superblocks + (1 << log2) - 1) >> log2;
      var starts = new List<int>();
      for (var start = 0; start < superblocks; start += step)
        starts.Add(start << sbShift);
      starts.Add(end);
      return [.. starts];
    }

    int[] _CodedStarts(int superblocks, int maximum, int end, out int widest) {
      widest = 0;
      var starts = new List<int>();
      for (var start = 0; start < superblocks;) {
        starts.Add(start << sbShift);
        var size = (int)reader.ReadNs((uint)Math.Min(superblocks - start, maximum)) + 1;
        widest = Math.Max(widest, size);
        start += size;
      }

      starts.Add(end);
      return [.. starts];
    }
  }

  private static void _ParseQuantizationParams(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh) {
    fh.BaseQIndex = (int)reader.ReadBits(8);
    fh.DeltaQYDc = reader.ReadDeltaQ();
    if (seq.NumPlanes > 1) {
      var diffUv = seq.SeparateUvDeltaQ && reader.ReadBool();
      fh.DeltaQUDc = reader.ReadDeltaQ();
      fh.DeltaQUAc = reader.ReadDeltaQ();
      fh.DeltaQVDc = diffUv ? reader.ReadDeltaQ() : fh.DeltaQUDc;
      fh.DeltaQVAc = diffUv ? reader.ReadDeltaQ() : fh.DeltaQUAc;
    }

    fh.UsingQMatrix = reader.ReadBool();
    if (fh.UsingQMatrix) {
      fh.QmY = (int)reader.ReadBits(4);
      fh.QmU = (int)reader.ReadBits(4);
      fh.QmV = seq.SeparateUvDeltaQ ? (int)reader.ReadBits(4) : fh.QmU;
    }
  }

  private static void _ParseSegmentationParams(Av1BitReader reader, Av1FrameHeader fh) {
    fh.SegmentationEnabled = reader.ReadBool();
    if (fh.SegmentationEnabled) {
      var updateData = true;
      if (fh.PrimaryRefFrame == Av1Constants.PrimaryRefNone)
        fh.SegmentationUpdateMap = true;
      else {
        fh.SegmentationUpdateMap = reader.ReadBool();
        fh.SegmentationTemporalUpdate = fh.SegmentationUpdateMap && reader.ReadBool();
        updateData = reader.ReadBool();
      }

      if (updateData)
        for (var i = 0; i < fh.SegmentFeatureData.Length; ++i) {
          var feature = i % Av1Constants.SegmentFeatures;
          var bits = _SegmentFeatureBits[feature];
          int maximum = _SegmentFeatureMaximum[feature];
          fh.SegmentFeatureEnabled[i] = reader.ReadBool();
          fh.SegmentFeatureData[i] = (short)(!fh.SegmentFeatureEnabled[i] ? 0
            : feature < Av1Constants.SegmentRefFrame ? Math.Clamp(reader.ReadSu(1 + bits), -maximum, maximum)
            : Math.Min((int)reader.ReadBits(bits), maximum));
        }
    } else {
      Array.Clear(fh.SegmentFeatureEnabled);
      Array.Clear(fh.SegmentFeatureData);
    }

    for (var i = 0; i < fh.SegmentFeatureEnabled.Length; ++i)
      if (fh.SegmentFeatureEnabled[i]) {
        fh.LastActiveSegId = i / Av1Constants.SegmentFeatures;
        fh.SegIdPreSkip |= i % Av1Constants.SegmentFeatures >= Av1Constants.SegmentRefFrame;
      }
  }

  /// <summary>AV1 5.9.17 delta_q_params() and 5.9.18 delta_lf_params().</summary>
  private static void _ParseDeltaParams(Av1BitReader reader, Av1FrameHeader fh) {
    fh.DeltaQPresent = fh.BaseQIndex > 0 && reader.ReadBool();
    if (!fh.DeltaQPresent)
      return;

    fh.DeltaQRes = (int)reader.ReadBits(2);
    fh.DeltaLfPresent = !fh.AllowIntraBc && reader.ReadBool();
    if (!fh.DeltaLfPresent)
      return;

    fh.DeltaLfRes = (int)reader.ReadBits(2);
    fh.DeltaLfMulti = reader.ReadBool();
  }

  private static void _ParseLoopFilterParams(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh) {
    if (fh.CodedLossless || fh.AllowIntraBc) {
      fh.LoopFilterRefDeltas = [1, 0, 0, 0, -1, 0, -1, -1];
      fh.LoopFilterModeDeltas = [0, 0];
      return;
    }

    fh.LoopFilterLevel[0] = (int)reader.ReadBits(6);
    fh.LoopFilterLevel[1] = (int)reader.ReadBits(6);
    if (seq.NumPlanes > 1 && (fh.LoopFilterLevel[0] != 0 || fh.LoopFilterLevel[1] != 0)) {
      fh.LoopFilterLevel[2] = (int)reader.ReadBits(6);
      fh.LoopFilterLevel[3] = (int)reader.ReadBits(6);
    }

    fh.LoopFilterSharpness = (int)reader.ReadBits(3);
    fh.LoopFilterDeltaEnabled = reader.ReadBool();
    if (!fh.LoopFilterDeltaEnabled || !reader.ReadBool())
      return;

    for (var i = 0; i < fh.LoopFilterRefDeltas.Length; ++i)
      if (reader.ReadBool())
        fh.LoopFilterRefDeltas[i] = reader.ReadSu(7);
    for (var i = 0; i < fh.LoopFilterModeDeltas.Length; ++i)
      if (reader.ReadBool())
        fh.LoopFilterModeDeltas[i] = reader.ReadSu(7);
  }

  private static void _ParseCdefParams(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh) {
    if (fh.CodedLossless || fh.AllowIntraBc || !seq.EnableCdef)
      return;

    fh.CdefDamping = (int)reader.ReadBits(2) + 3;
    fh.CdefBits = (int)reader.ReadBits(2);
    for (var i = 0; i < 1 << fh.CdefBits; ++i) {
      (fh.CdefYPriStrength[i], fh.CdefYSecStrength[i]) = _ReadStrengths();
      if (seq.NumPlanes > 1)
        (fh.CdefUvPriStrength[i], fh.CdefUvSecStrength[i]) = _ReadStrengths();
    }

    (int, int) _ReadStrengths() {
      var primary = (int)reader.ReadBits(4);
      var secondary = (int)reader.ReadBits(2);
      return (primary, secondary == 3 ? 4 : secondary);
    }
  }

  private static void _ParseLrParams(Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh) {
    if (fh.AllLossless || fh.AllowIntraBc || !seq.EnableRestoration)
      return;

    var usesChroma = false;
    for (var i = 0; i < seq.NumPlanes; ++i) {
      // lr_type is coded in an order of its own (Remap_Lr_Type).
      fh.LrType[i] = reader.ReadBits(2) switch {
        0 => Av1RestorationType.None,
        1 => Av1RestorationType.Switchable,
        2 => Av1RestorationType.Wiener,
        _ => Av1RestorationType.SgrProj,
      };
      if (fh.LrType[i] == Av1RestorationType.None)
        continue;

      fh.UsesLr = true;
      usesChroma |= i > 0;
    }

    if (!fh.UsesLr)
      return;

    var unitShift = (int)reader.ReadBits(1);
    if (seq.Use128x128Superblock)
      ++unitShift;
    else if (unitShift != 0)
      unitShift += (int)reader.ReadBits(1);

    var uvShift = seq.SubsamplingX != 0 && seq.SubsamplingY != 0 && usesChroma ? (int)reader.ReadBits(1) : 0;
    fh.LoopRestorationSize[0] = Av1Constants.RestorationTileSizeMax >> (2 - unitShift);
    fh.LoopRestorationSize[1] = fh.LoopRestorationSize[2] = fh.LoopRestorationSize[0] >> uvShift;
  }

  /// <summary>AV1 5.9.22 skip_mode_params() up to the flag: finds the nearest reference on either side
  /// of the frame, or the nearest two before it.</summary>
  private bool _FindSkipModeFrames(Av1SequenceHeader seq, int[] hints) {
    if (this.IsIntraFrame || !this.ReferenceSelect || !seq.EnableOrderHint)
      return false;

    var forward = -1;
    var backward = -1;
    var forwardHint = 0;
    var backwardHint = 0;
    for (var i = 0; i < Av1Constants.RefsPerFrame; ++i) {
      var hint = hints[this.RefFrameIndices[i]];
      switch (seq.RelativeDistance(hint, this.OrderHint)) {
        case < 0 when forward < 0 || seq.RelativeDistance(hint, forwardHint) > 0:
          (forward, forwardHint) = (i, hint);
          break;
        case > 0 when backward < 0 || seq.RelativeDistance(hint, backwardHint) < 0:
          (backward, backwardHint) = (i, hint);
          break;
      }
    }

    if (forward < 0)
      return false;

    var second = backward;
    if (second < 0) {
      var secondHint = 0;
      for (var i = 0; i < Av1Constants.RefsPerFrame; ++i) {
        var hint = hints[this.RefFrameIndices[i]];
        if (seq.RelativeDistance(hint, forwardHint) < 0 && (second < 0 || seq.RelativeDistance(hint, secondHint) > 0))
          (second, secondHint) = (i, hint);
      }
    }

    if (second < 0)
      return false;

    this.SkipModeFrame[0] = Av1Constants.LastFrame + Math.Min(forward, second);
    this.SkipModeFrame[1] = Av1Constants.LastFrame + Math.Max(forward, second);
    return true;
  }

  private static void _ParseGlobalMotion(Av1BitReader reader, Av1FrameHeader fh, int[] previous) {
    var parameters = fh.GmParams;
    for (var frame = Av1Constants.LastFrame; frame <= Av1Constants.AltRefFrame; ++frame) {
      var type = !reader.ReadBool() ? Av1WarpType.Identity
        : reader.ReadBool() ? Av1WarpType.RotZoom
        : reader.ReadBool() ? Av1WarpType.Translation
        : Av1WarpType.Affine;
      fh.GmType[frame] = type;

      var at = frame * 6;
      if (type >= Av1WarpType.RotZoom) {
        _Read(2);
        _Read(3);
        if (type == Av1WarpType.Affine) {
          _Read(4);
          _Read(5);
        } else {
          parameters[at + 4] = -parameters[at + 3];
          parameters[at + 5] = parameters[at + 2];
        }
      }

      if (type >= Av1WarpType.Translation) {
        _Read(0);
        _Read(1);
      }

      void _Read(int index) {
        var absoluteBits = 12;
        var precisionBits = 15;
        if (index < 2) {
          var coarser = type == Av1WarpType.Translation && !fh.AllowHighPrecisionMv ? 1 : 0;
          (absoluteBits, precisionBits) = type == Av1WarpType.Translation ? (9 - coarser, 3 - coarser) : (12, 6);
        }

        var shift = Av1Constants.WarpedModelPrecBits - precisionBits;
        var isDiagonal = index % 3 == 2;
        var maximum = 1 << absoluteBits;
        var reference = (previous[at + index] >> shift) - (isDiagonal ? 1 << precisionBits : 0);
        var value = _ReadSignedSubexpWithRef(reader, -maximum, maximum + 1, reference);
        parameters[at + index] = (value << shift) + (isDiagonal ? 1 << Av1Constants.WarpedModelPrecBits : 0);
      }
    }
  }

  /// <summary>AV1 5.9.26 decode_signed_subexp_with_ref().</summary>
  private static int _ReadSignedSubexpWithRef(Av1BitReader reader, int low, int high, int reference) {
    var mx = high - low;
    var r = reference - low;
    var v = _ReadSubexp(reader, mx);
    return low + (r << 1 <= mx ? Av1SymbolDecoder.InverseRecenter(r, v) : mx - 1 - Av1SymbolDecoder.InverseRecenter(mx - 1 - r, v));
  }

  private static int _ReadSubexp(Av1BitReader reader, int numSyms) {
    const int K = 3;
    var mk = 0;
    for (var i = 0;; ++i) {
      var bits = i != 0 ? K + i - 1 : K;
      var a = 1 << bits;
      if (numSyms <= mk + 3 * a)
        return (int)reader.ReadNs((uint)(numSyms - mk)) + mk;
      if (!reader.ReadBool())
        return (int)reader.ReadBits(bits) + mk;
      mk += a;
    }
  }

  private static Av1FilmGrainParams? _ParseFilmGrain(
    Av1BitReader reader, Av1SequenceHeader seq, Av1FrameHeader fh, Av1ReferenceFrame?[] references
  ) {
    if (!reader.ReadBool())
      return null;

    var seed = (int)reader.ReadBits(16);
    if (fh.FrameType == Av1FrameType.Inter && !reader.ReadBool()) {
      var source = references[(int)reader.ReadBits(3)]
        ?? throw new InvalidDataException("AV1: the frame takes its film grain from a missing reference.");
      return source.Header.FilmGrain is { } grain ? grain with { Seed = seed } : null;
    }

    var pointsY = _ReadPoints();
    var fromLuma = !seq.MonoChrome && reader.ReadBool();
    (byte, byte)[] pointsCb = [];
    (byte, byte)[] pointsCr = [];
    if (!seq.MonoChrome && !fromLuma && (seq.SubsamplingX == 0 || seq.SubsamplingY == 0 || pointsY.Length > 0)) {
      pointsCb = _ReadPoints();
      pointsCr = _ReadPoints();
    }

    var scalingShift = (int)reader.ReadBits(2) + 8;
    var lag = (int)reader.ReadBits(2);
    var lumaCount = 2 * lag * (lag + 1);
    var chromaCount = pointsY.Length > 0 ? lumaCount + 1 : lumaCount;
    var coeffsY = _ReadCoefficients(pointsY.Length > 0 ? lumaCount : 0);
    var coeffsCb = _ReadCoefficients(fromLuma || pointsCb.Length > 0 ? chromaCount : 0);
    var coeffsCr = _ReadCoefficients(fromLuma || pointsCr.Length > 0 ? chromaCount : 0);
    var coeffShift = (int)reader.ReadBits(2) + 6;
    var scaleShift = (int)reader.ReadBits(2);
    var (cbMult, cbLumaMult, cbOffset) = _ReadMultipliers(pointsCb.Length > 0);
    var (crMult, crLumaMult, crOffset) = _ReadMultipliers(pointsCr.Length > 0);
    return new(
      seed, pointsY, fromLuma, pointsCb, pointsCr, scalingShift, lag, coeffsY, coeffsCb, coeffsCr, coeffShift, scaleShift,
      cbMult, cbLumaMult, cbOffset, crMult, crLumaMult, crOffset, reader.ReadBool(), reader.ReadBool());

    (byte, byte)[] _ReadPoints() {
      var points = new (byte, byte)[reader.ReadBits(4)];
      for (var i = 0; i < points.Length; ++i)
        points[i] = ((byte)reader.ReadBits(8), (byte)reader.ReadBits(8));
      for (var i = 1; i < points.Length; ++i)
        if (points[i].Item1 <= points[i - 1].Item1)
          throw new InvalidDataException("AV1: the film grain scaling points are not in order.");
      return points;
    }

    sbyte[] _ReadCoefficients(int count) {
      // The filter always has room for the luma term, which stays zero when luma carries no noise.
      var result = new sbyte[lumaCount + 1];
      for (var i = 0; i < count; ++i)
        result[i] = (sbyte)((int)reader.ReadBits(8) - 128);
      return result;
    }

    (int, int, int) _ReadMultipliers(bool present) =>
      present ? ((int)reader.ReadBits(8), (int)reader.ReadBits(8), (int)reader.ReadBits(9)) : (0, 0, 0);
  }

  private static int _TileLog2(int blockSize, int target) {
    var k = 0;
    while ((blockSize << k) < target)
      ++k;
    return k;
  }
}
