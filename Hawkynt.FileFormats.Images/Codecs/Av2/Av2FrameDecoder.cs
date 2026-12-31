using System;
using static FileFormat.Codecs.Av2.Av2Math;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Av2;

/// <summary>Decodes the units of one extended layer.</summary>
/// <remarks>The names follow the syntax elements and processes of the specification, so that the two can be read side by side.</remarks>
internal sealed partial class Av2FrameDecoder {
  private const int _Unwritten = -2;
  private const int _ObuContentInterpretation = 24;

  private readonly Av2ReferenceSlot?[] _slots = new Av2ReferenceSlot?[Av2Constants.NumRefFrames];
  private readonly Dictionary<int, byte[]> _sequenceHeaders = [];
  private readonly Av2FilmGrain?[] _grainModels = new Av2FilmGrain?[8];
  private readonly ushort[] _cdf = new ushort[Av2CdfLayout.Length];
  private readonly ushort[] _savedCdf = new ushort[Av2CdfLayout.Length];
  private readonly Action<Av2Picture> _output;
  private readonly Av2ColorDescription?[] _colors = new Av2ColorDescription?[8];
  private readonly bool[] _hasNewColors = new bool[8];
  private byte[]? _activeSequenceHeader;
  private Av2BitReader _reader = new([], 0, 0);
  private Av2FilmGrain _grain = new();
  private Av2FilmGrain _currentGrain = new();
  private Av2FrameState _frameState = new();
  private int _frameCounter = -1;
  private (int Rows, int Columns, int SubsamplingX, int SubsamplingY, int Planes) _allocated;

  internal Av2FrameDecoder(Action<Av2Picture> output) {
    this._output = output;
    this._AllocateFixed();
    Array.Fill(this._refLongTermId, -1);
    Array.Fill(this._qmMLayerId, -1);
    Array.Fill(this._qmTLayerId, -1);
    for (var i = 0; i < this._qmNumPlanes.Length; ++i)
      this._qmNumPlanes[i] = 3;
  }

  /// <summary>Decodes one unit; <paramref name="start"/> is the position of its header.</summary>
  internal void DecodeUnit(byte[] data, int start, int end) {
    this._reader = new(data, start, end);
    this._obuHeaderExtensionFlag = this._reader.ReadFlag();
    this._obuType = this._reader.ReadBits(5);
    this._obuTlayerId = this._reader.ReadBits(2);
    this._obuMlayerId = this._obuHeaderExtensionFlag ? this._reader.ReadBits(3) : 0;
    this._obuXlayerId = this._obuHeaderExtensionFlag ? this._reader.ReadBits(5) : 0;
    var size = end - (this._reader.Position >> 3);
    switch (this._obuType) {
      case Av2Constants.ObuSequenceHeader:
        this._StoreSequenceHeader(data, start, end);
        break;
      case Av2Constants.ObuTemporalDelimiter:
        this._firstPictureInTU = 1;
        Array.Clear(this._hasNewColors);
        this._seenFrameHeader = 0;
        break;
      case Av2Constants.ObuMultiFrameHeader:
        this._RequireSequenceHeader();
        this._MultiFrameHeaderObu();
        break;
      case Av2Constants.ObuQuantizationMatrix:
        this._RequireSequenceHeader();
        this._QuantizerMatrixObu();
        break;
      case Av2Constants.ObuFilmGrain:
        this._FilmGrainObu();
        break;
      case _ObuContentInterpretation:
        this._colors[this._obuMlayerId] = Av2ColorDescription.Read(this._reader);
        this._hasNewColors[this._obuMlayerId] = true;
        break;
      default:
        if (this._IsSef() || this._IsTipFrame() || this._obuType == Av2Constants.ObuBridgeFrame) {
          this._RequireSequenceHeader();
          this._FrameHeader(true);
        } else if (this._IsTileGroup()) {
          this._RequireSequenceHeader();
          if (this._obuType is Av2Constants.ObuClosedLoopKey or Av2Constants.ObuOpenLoopKey && !this._hasNewColors[this._obuMlayerId])
            this._colors[this._obuMlayerId] = null;
          this._TileGroupObu(size);
        }

        break;
    }
  }

  /// <summary>Hands out the pictures that still wait for their turn.</summary>
  internal void Flush() => this._FlushImplicitOutputFrames(false);

  /// <summary>Drops the references after damage; the sequence headers stay.</summary>
  internal void Forget() {
    Array.Clear(this._slots);
    Array.Clear(this._refValid);
    this._seenFrameHeader = 0;
    this._firstPictureInTU = 1;
  }

  private static InvalidDataException _MissingReference() => new("An AV2 frame refers to a picture that is not there.");

  private void _RequireSequenceHeader() {
    if (this._sequenceHeaders.Count == 0)
      throw new InvalidDataException("An AV2 frame comes before the sequence header.");
  }

  private int _GetPosition() => this._reader.Position;

  private void _ByteAlignment() => this._reader.AlignToByte();

  /// <summary>5.2.3, Trailing bits syntax.</summary>
  private void _TrailingBits(int count) { }

  #region sequence headers

  private void _StoreSequenceHeader(byte[] data, int start, int end) {
    var body = data[(this._reader.Position >> 3)..end];
    var id = new Av2BitReader(body, 0, body.Length).ReadUvlc();
    if (this._sequenceHeaders.TryGetValue(id, out var known) && known.AsSpan().SequenceEqual(body))
      return;

    this._sequenceHeaders[id] = body;
    if (this._activeSequenceHeader == null)
      this._LoadSequenceHeader(id);
  }

  private void _LoadSequenceHeader(int id) {
    if (!this._sequenceHeaders.TryGetValue(id, out var body))
      throw new InvalidDataException("An AV2 frame names a sequence header that is not there.");

    if (ReferenceEquals(body, this._activeSequenceHeader))
      return;

    var reader = this._reader;
    this._reader = new(body, 0, body.Length);
    try {
      this._SequenceHeaderObu();
      this._activeSequenceHeader = body;
    } finally {
      this._reader = reader;
    }
  }

  private void _SaveSequenceHeader() { }

  private void _ActivateLayerConfigurationRecord(int id) { }

  private int _LookupBitdepth(int index) => index switch {
    0 => 10,
    1 => 8,
    _ => throw new NotSupportedException("AV2 video with an unknown bit depth is not supported."),
  };

  private int _LookupMaxq(int index) => index == 0 ? Av2Constants.Maxq10Bits : Av2Constants.Maxq8Bits;

  #endregion

  #region state of a frame

  private void _OnFrameSize() {
    if ((long)this._frameWidth * this._frameHeight > 1L << 29)
      throw new NotSupportedException("The AV2 picture is too large.");
    if (this._cropWidth <= 0 || this._cropHeight <= 0)
      throw new InvalidDataException("The AV2 picture is cropped away.");

    var wanted = (this._miRows, this._miCols, this._subsamplingX, this._subsamplingY, this._numPlanes);
    if (wanted != this._allocated) {
      this._AllocateFrame();
      this._AllocatePictures();
      this._AllocateMotion();
      this._allocated = wanted;
    } else
      this._ReplaceKeptBuffers();

    this._isPictureKept = false;

    foreach (var row in this._refFrames)
      Array.Fill(row, _Unwritten);
    this._frameState = new();
  }

  private bool _IsWritten(int row, int column) => this._refFrames[row][column * 2] != _Unwritten;

  private void _AllocatePictures() {
    this._currFrame = this._NewPicture();
    this._cdefFrame = this._NewPicture();
    this._restoredFrame = this._NewPicture();
    this._lrFrame = this._restoredFrame;
  }

  private ushort[][][] _NewPicture() {
    var rows = ((this._miRows + 63) & ~63) * 4 + 16;
    var columns = ((this._miCols + 63) & ~63) * 4 + 16;
    var result = new ushort[3][][];
    for (var plane = 0; plane < 3; ++plane)
      result[plane] = plane < this._numPlanes
        ? Grid<ushort>(plane > 0 ? rows >> this._subsamplingY : rows, plane > 0 ? columns >> this._subsamplingX : columns)
        : [];
    return result;
  }

  private void _AllocateMotion() {
    var rows = ((this._miRows + 63) & ~63) / 2 + 2;
    var columns = ((this._miCols + 63) & ~63) / 2 + 2;
    this._mfRefFrames = Grid<int>(rows, columns * 2);
    this._mfMvs = Grid<Av2Mv>(rows, columns * 2);
    this._segmentIds = Grid<int>(((this._miRows + 63) & ~63) + 4, ((this._miCols + 63) & ~63) + 4);
    foreach (var row in this._mfRefFrames)
      Array.Fill(row, -1);
  }

  private void _SetupPastIndependence() {
    foreach (var row in this._featureData)
      Array.Clear(row);
    foreach (var row in this._featureEnabled)
      Array.Clear(row);
    foreach (var row in this._prevSegmentIds)
      Array.Clear(row);
    foreach (var model in this._prevGmParams)
      for (var i = 0; i < 6; ++i)
        model[i] = i % 3 == 2 ? 1 << Av2Constants.WarpedmodelPrecBits : 0;
    Array.Clear(this._ccsoPlanes);
  }

  private void _LoadPrevious() => Copy(this._savedGmParams[this._refFrameIdx[this._derivedPrimaryRefFrame]], this._prevGmParams);

  private void _LoadPreviousSegmentIds() {
    var slot = this._refFrameIdx[this._derivedPrimaryRefFrame];
    var saved = this._slots[slot]?.SegmentIds;
    var usable = this._segmentationEnabled && saved != null && this._refMiCols[slot] == this._miCols && this._refMiRows[slot] == this._miRows;
    for (var row = 0; row < this._prevSegmentIds.Length; ++row)
      if (usable)
        saved![row].CopyTo(this._prevSegmentIds[row], 0);
      else
        Array.Clear(this._prevSegmentIds[row]);
  }

  private void _LoadCcsoParams(int slot, int plane) {
    var saved = this._slots[slot] ?? throw _MissingReference();
    var from = saved.Ccso[plane];
    this._ccsoLumaSizeLog2 = saved.CcsoLumaSizeLog2;
    this._ccsoPlanes[plane] = from.Enabled;
    this._ccsoScaleIdx[plane] = from.ScaleIndex;
    this._ccsoBoOnly[plane] = from.BandOnly;
    this._ccsoQuantIdx[plane] = from.QuantIndex;
    this._ccsoExtFilter[plane] = from.Filter;
    this._ccsoMaxBandLog2[plane] = from.BandLog2;
    this._ccsoEdgeClf[plane] = from.EdgeClassifier;
    for (var i = 0; i < from.Offsets.Length; ++i)
      Copy(from.Offsets[i], this._ccsoFilterOffset[plane][i]);
    Copy(from.Blocks, this._ccsoBlks[plane]);
  }

  private Av2CcsoParameters _SaveCcsoParams(int plane) => new(
    this._ccsoPlanes[plane],
    this._ccsoScaleIdx[plane],
    this._ccsoBoOnly[plane],
    this._ccsoQuantIdx[plane],
    this._ccsoExtFilter[plane],
    this._ccsoMaxBandLog2[plane],
    this._ccsoEdgeClf[plane],
    Array.ConvertAll(this._ccsoFilterOffset[plane], static band => Array.ConvertAll(band, static row => (int[])row.Clone())),
    Array.ConvertAll(this._ccsoBlks[plane], static row => (int[])row.Clone())
  );

  /// <summary>7.12.2.19, Sorting process.</summary>
  private void _SwapStack(int i, int j) {
    (this._weightStack[i], this._weightStack[j]) = (this._weightStack[j], this._weightStack[i]);
    (this._refStackCwp[i], this._refStackCwp[j]) = (this._refStackCwp[j], this._refStackCwp[i]);
    (this._refStackRowOffset[i], this._refStackRowOffset[j]) = (this._refStackRowOffset[j], this._refStackRowOffset[i]);
    (this._refStackColOffset[i], this._refStackColOffset[j]) = (this._refStackColOffset[j], this._refStackColOffset[i]);
    (this._refStackMv[i], this._refStackMv[j]) = (this._refStackMv[j], this._refStackMv[i]);
  }

  private void _Sort(int[] values, int first, int last) => Array.Sort(values, first, last - first + 1);

  #endregion

  #region intra prediction helpers

  private void _SwapPred() => (this._pred, this._firstPred) = (this._firstPred, this._pred);

  private void _CopyEdges(int[] target, int[] source) => source.CopyTo(target, 0);

  /// <summary>7.13.3.27, Wedge mask process.</summary>
  private void _WedgeMask(int w, int h) {
    var source = Av2WedgeMasks.Get(this._miSize, this._wedgeSign, this._wedgeIndex);
    for (var row = 0; row < h; ++row)
      for (var column = 0; column < w; ++column)
        this._mask[row][column] = source[row * w + column];
  }

  private int _Clip1(int value) => Clip3(0, (1 << this._bitDepth) - 1, value);

  private int _Clip1(long value) => (int)Clip3(0L, (1 << this._bitDepth) - 1, value);

  private long _Diag(long factor, int shift, long value) => Clip3((long)int.MinValue, int.MaxValue, Round2Signed(value * factor, shift));

  private long _OneLong() => 1;

  #endregion

  #region film grain

  private void _SaveGrainModel(int index) => this._grainModels[index] = this._grain.Clone();

  private void _LoadGrainModel(int index) {
    var saved = this._grainModels[index] ?? throw new InvalidDataException("An AV2 frame names film grain that is not there.");
    var seed = this._grain.GrainSeed;
    var apply = this._grain.ApplyGrain;
    this._grain = saved.Clone();
    this._grain.GrainSeed = seed;
    this._grain.ApplyGrain = apply;
  }

  private void _SaveGrainParams(int slot) {
    if (this._slots[slot] is { } target)
      this._slots[slot] = target with { Grain = this._grain.Clone() };
  }

  #endregion

  #region end of a frame

  private void _DecodeFrameWrapup() {
    if (!this._showExistingFrame)
      this._FilterFrame();

    this._currentGrain = this._grain.Clone();
    this._UpdateReferences();
    if (this._showExistingFrame)
      this._OutputFrameBuffers(this._deriveSefOrderHint ? this._frameToShowMapIdx : -1);
    else if (this._immediateOutputFrame && !this._frameState.IsOutput)
      this._OutputFrameBuffers(-1);
  }

  private void _FilterFrame() {
    if (this._tipFrameMode == Av2Constants.TipFrameAsOutput) {
      if (this._applyDeblockingFilterTip)
        this._DeblockTip();
      this._lrFrame = this._currFrame;
      return;
    }

    if (this._bruInactive) {
      this._lrFrame = this._frameStore[this._refFrameIdx[this._bruRef]] ?? throw _MissingReference();
      foreach (var row in this._mfRefFrames)
        Array.Fill(row, this._bruRef);
      foreach (var row in this._mfMvs)
        Array.Clear(row);
      return;
    }

    if (this._applyDeblockingFilter[0] != 0 || this._applyDeblockingFilter[1] != 0)
      this._DeblockFrame();
    if (this._cdefFrameEnable)
      this._CdefFrame();
    else
      _CopyPicture(this._currFrame, this._cdefFrame);
    this._CcsoFrame();
    if (this._usesLr || this._gdfFrameEnable) {
      this._lrFrame = this._restoredFrame;
      _CopyPicture(this._cdefFrame, this._lrFrame);
      this._LoopRestorationFrame();
    } else
      this._lrFrame = this._cdefFrame;

    if (this._segmentationEnabled && !this._segmentationUpdateMap)
      Copy(this._prevSegmentIds, this._segmentIds);
  }

  private ushort[][][] _restoredFrame = [];

  private static void _CopyPicture(ushort[][][] source, ushort[][][] target) {
    for (var plane = 0; plane < 3; ++plane)
      for (var row = 0; row < source[plane].Length; ++row)
        source[plane][row].CopyTo(target[plane][row], 0);
  }

  private void _UpdateReferences() {
    ++this._frameCounter;
    if (this._refreshFrameFlags == 0) {
      return;
    }

    var first = true;
    var slot = new Av2ReferenceSlot(
      this._frameState,
      this._cropLeft,
      this._cropTop,
      this._cropWidth,
      this._cropHeight,
      this._subsamplingX,
      this._subsamplingY,
      this._bitDepth,
      this._numPlanes,
      this._filmGrainParamsPresent,
      this._obuMlayerId,
      this._CurrentColor(),
      this._currentGrain,
      (ushort[])this._cdf.Clone(),
      this._segmentIds,
      this._ccsoLumaSizeLog2,
      [this._SaveCcsoParams(0), this._SaveCcsoParams(1), this._SaveCcsoParams(2)]
    );
    for (var i = 0; i < Av2Constants.NumRefFrames; ++i) {
      if (((this._refreshFrameFlags >> i) & 1) == 0)
        continue;

      if (this._IsFrameEligibleForOutput(i))
        this._OutputFrameBuffers(i);

      this._refValid[i] = this._frameType is Av2Constants.KeyFrame or Av2Constants.SwitchFrame ? first ? 1 : 0 : 1;
      first = false;
      this._slots[i] = slot;
      this._refFrameWidth[i] = this._frameWidth;
      this._refFrameHeight[i] = this._frameHeight;
      this._refMiCols[i] = this._miCols;
      this._refMiRows[i] = this._miRows;
      this._refFrameType[i] = this._frameType;
      this._refLongTermId[i] = this._longTermId;
      this._refOutputOrder[i] = this._OutputOrdering(-1);
      this._refImplicitOutputFrame[i] = this._implicitOutputFrame ? 1 : 0;
      this._refImmediateOutputFrame[i] = this._immediateOutputFrame ? 1 : 0;
      this._refOrderHint[i] = this._orderHint;
      this._refOrderHintLsbs[i] = this._orderHintLsbs;
      this._refBaseQIdx[i] = this._baseQIdx;
      this._refDeltaQUAc[i] = this._deltaQUAc;
      this._refDeltaQVAc[i] = this._deltaQVAc;
      Copy(this._frameFiltersOn, this._refFrameFiltersOn[i]);
      for (var plane = 0; plane < 3; ++plane)
        Copy(this._frameLrWienerNs[plane], this._refFrameLrWienerNs[i][plane]);
      this._refNumFilterClasses[i] = this._numFilterClasses;
      this._refCounter[i] = this._frameCounter;
      this._refNumTotalRefs[i] = this._numTotalRefs;
      this._refTLayerId[i] = this._obuTlayerId;
      this._refMLayerId[i] = this._obuMlayerId;
      Copy(this._orderHints, this._savedOrderHints[i]);
      this._frameStore[i] = this._lrFrame;
      this._savedRefFrames[i] = this._mfRefFrames;
      this._savedMvs[i] = this._mfMvs;
      Copy(this._gmParams, this._savedGmParams[i]);
    }

    this._isPictureKept = true;
  }

  private bool _isPictureKept;

  /// <summary>The colours of the layer, or those of the next lower layer that tells them.</summary>
  private Av2ColorDescription _CurrentColor() {
    for (var layer = this._obuMlayerId; layer >= 0; --layer)
      if (this._colors[layer] is { } color)
        return color;
    return Av2ColorDescription.Unknown;
  }

  /// <summary>Gives the frame buffers of its own in place of those a reference picture holds.</summary>
  private void _ReplaceKeptBuffers() {
    if (!this._isPictureKept)
      return;

    if (ReferenceEquals(this._lrFrame, this._currFrame))
      this._currFrame = this._NewPicture();
    else if (ReferenceEquals(this._lrFrame, this._cdefFrame))
      this._cdefFrame = this._NewPicture();
    else if (ReferenceEquals(this._lrFrame, this._restoredFrame))
      this._restoredFrame = this._NewPicture();
    this._AllocateMotion();
  }

  #endregion

  #region output

  private bool _IsFrameEligibleForOutput(int slot) =>
    this._slots[slot] is { } saved
    && !saved.State.IsOutput
    && this._refImplicitOutputFrame[slot] != 0
    && this._refValid[slot] != 0
    && this._refOrderHint[slot] != Av2Constants.RestrictedOh;

  /// <summary>7.21.5, Flush implicit output frames process.</summary>
  private void _FlushImplicitOutputFrames(bool olkLimit) {
    while (true) {
      var found = -1;
      var order = -1;
      for (var i = 0; i < Av2Constants.NumRefFrames; ++i)
        if (this._IsFrameEligibleForOutput(i) && (found < 0 || this._refOutputOrder[i] <= order) && !(olkLimit && this._refOrderHint[i] >= this._olkTUOrderHint)) {
          found = i;
          order = this._refOutputOrder[i];
        }

      if (found < 0)
        return;
      this._OutputProcess(found);
    }
  }

  private void _OutputProcess(int slot) {
    var isMixed = slot < 0 && this._showExistingFrame;
    if (isMixed)
      slot = this._frameToShowMapIdx;

    ushort[][][] source;
    Av2FilmGrain grain;
    int left, top, width, height, bitDepth, planes;
    int subX, subY;
    int layer;
    Av2ColorDescription color;
    bool hasGrain;
    if (slot >= 0) {
      var saved = this._slots[slot] ?? throw _MissingReference();
      if (!isMixed)
        saved.State.IsOutput = true;
      source = this._frameStore[slot];
      grain = isMixed ? this._currentGrain : saved.Grain;
      (layer, color) = (saved.Layer, saved.Color);
      (left, top, width, height) = (saved.CropLeft, saved.CropTop, saved.CropWidth, saved.CropHeight);
      (bitDepth, planes, subX, subY, hasGrain) = (saved.BitDepth, saved.Planes, saved.SubsamplingX, saved.SubsamplingY, saved.HasFilmGrain);
    } else {
      this._frameState.IsOutput = true;
      source = this._lrFrame;
      grain = this._currentGrain;
      (layer, color) = (this._obuMlayerId, this._CurrentColor());
      (left, top, width, height) = (this._cropLeft, this._cropTop, this._cropWidth, this._cropHeight);
      (bitDepth, planes, subX, subY, hasGrain) = (this._bitDepth, this._numPlanes, this._subsamplingX, this._subsamplingY, this._filmGrainParamsPresent);
    }

    var result = new ushort[planes][][];
    for (var plane = 0; plane < planes; ++plane) {
      var shiftX = plane > 0 ? subX : 0;
      var shiftY = plane > 0 ? subY : 0;
      result[plane] = Grid<ushort>((height + shiftY) >> shiftY, (width + shiftX) >> shiftX);
      for (var row = 0; row < result[plane].Length; ++row)
        source[plane][row + (top >> shiftY)].AsSpan(left >> shiftX, result[plane][row].Length).CopyTo(result[plane][row]);
    }

    if (hasGrain && grain.ApplyGrain)
      this._AddFilmGrain(result, grain, width, height, subX, subY, bitDepth, planes);

    this._output(new(width, height, bitDepth, subX, subY, layer, color, result));
  }

  private void _AddFilmGrain(ushort[][][] planes, Av2FilmGrain grain, int width, int height, int subX, int subY, int bitDepth, int count) {
    var current = this._grain;
    this._grain = grain;
    this._randomRegister = grain.GrainSeed;
    this._grainMin = -(1 << (bitDepth - 1));
    this._grainMax = (1 << (bitDepth - 1)) - 1;
    this._outY = planes[0];
    this._outU = count > 1 ? planes[1] : [];
    this._outV = count > 1 ? planes[2] : [];
    this._GenerateGrain(subX, subY, bitDepth);
    this._ScalingLookupInit(count);
    this._AddNoise(width, height, subX, subY, bitDepth, count);
    this._grain = current;
  }

  #endregion
}
