using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Codecs.H265;

/// <summary>
/// Decodes the layers of a scalable or multiview stream into the pictures an output layer set shows — ITU-T H.265,
/// Annexes F, G and H.
/// </summary>
/// <remarks>
/// Every layer is a stream of its own with its own reference pictures, which may in addition predict from the pictures
/// that lower layers have in the same access unit. What is shown is decided for whole access units, so output is kept
/// apart from the reference pictures here.
/// </remarks>
internal sealed class H265LayerDecoder(Func<H265VideoParameterSet, H265OutputLayerSet> select) {

  /// <summary>What decoding a layer leaves behind for its next picture.</summary>
  private sealed class LayerState(int position, H265Layer layer) {

    internal int Position { get; } = position;

    internal H265Layer Layer { get; } = layer;

    internal H265ReferencePictures References { get; } = new();

    /// <summary><c>LayerInitializedFlag</c>: whether a picture was met decoding of the layer can begin at.</summary>
    internal bool IsInitialized { get; set; }

    /// <summary><c>FirstPicInLayerDecodedFlag</c>.</summary>
    internal bool HasDecoded { get; set; }

    /// <summary>Whether the layer begins anew: at the start, and after an end of sequence.</summary>
    internal bool IsAtStart { get; set; } = true;

    /// <summary><c>NoRaslOutputFlag</c> of the last random access point, whose skipped leading pictures it decides on.</summary>
    internal bool SkipsLeading { get; set; }

    /// <summary><c>PrevPicOrderCnt</c>.</summary>
    internal int PreviousOrderCount { get; set; }

    /// <summary><c>PocDecrementedInDPBFlag</c>.</summary>
    internal bool IsShifted { get; set; }

    /// <summary>The period of order counts the last picture belonged to, or -1.</summary>
    internal int ResetPeriod { get; set; } = -1;

    internal H265NalUnit? SequenceSource { get; set; }

    internal H265SequenceParameterSet? Sequence { get; set; }

    internal H265PictureParameterSet? PictureSet { get; set; }
  }

  /// <summary>An access unit that waits to be shown.</summary>
  private sealed record WaitingUnit(int OrderCount, H265Picture[] Pictures);

  private readonly Dictionary<int, H265VideoParameterSet> _videoSets = [];
  private readonly Dictionary<int, byte[]> _videoPayloads = [];
  private readonly Dictionary<int, H265NalUnit> _sequenceSets = [];
  private readonly Dictionary<int, H265PictureParameterSet> _pictureSets = [];

  private H265VideoParameterSet? _active;
  private H265OutputLayerSet _shown = null!;
  private readonly Dictionary<int, LayerState> _layers = [];

  /// <summary>Whether the next random access point of the lowest layer follows an end of sequence.</summary>
  private bool _sequenceEnded = true;
  private int _resetPeriod = -1;

  private readonly SortedDictionary<int, H265Picture> _unit = [];
  private int _lastLayerInUnit = -1;
  private readonly List<WaitingUnit> _waiting = [];
  private readonly Queue<H265Picture[]> _ready = [];
  private bool _sawOutputLayer;

  private H265FrameDecoder? _frame;
  private LayerState _state = null!;
  private H265SliceHeader? _lastIndependentHeader;
  private IReadOnlyList<H265Picture>[] _lists = [[], []];
  private readonly Dictionary<int, H265Picture> _interLayer = [];
  private readonly List<(H265Picture Picture, H265ReferenceMarking Marking)> _borrowed = [];

  /// <summary>Whether a video parameter set was met that asks for more than the base layer alone.</summary>
  internal bool IsEngaged { get; private set; }

  /// <summary>The picture most recently finished, in decoding order.</summary>
  internal H265Picture? LastFinishedPicture { get; private set; }

  internal int ViewOf(int layerId) => this._layers.GetValueOrDefault(layerId)?.Layer.ViewId ?? 0;

  /// <summary>Takes the pictures one access unit shows, lowest layer first.</summary>
  internal bool TryTakeUnit(out H265Picture[] pictures) => this._ready.TryDequeue(out pictures!);

  /// <summary>Keeps a parameter set. What it means may depend on the layer that uses it, so that is settled there.</summary>
  internal void AcceptParameterSet(H265NalUnit nal) {
    switch (nal.Type) {
      case H265NalUnitType.VideoParameterSet: {
        if (nal.Payload.Length == 0)
          throw new InvalidDataException("An H.265 video parameter set is empty.");

        var id = nal.Payload[0] >> 4;
        if (this._videoPayloads.TryGetValue(id, out var known) && known.AsSpan().SequenceEqual(nal.Payload))
          return;

        var set = H265VideoParameterSet.Parse(nal.Payload);
        this._videoSets[id] = set;
        this._videoPayloads[id] = nal.Payload;
        if (!set.HasLayers || select(set).Needed is not [var lowest, .. var higher])
          break;

        if (lowest == 0 && !set.IsBaseLayerInternal)
          throw new NotSupportedException(
            "The layers of this H.265 stream predict from a base layer that is not part of it "
            + "(vps_base_layer_internal_flag, clause F.7.4.3.1). Decoding against an external base layer is not implemented.");

        this.IsEngaged |= lowest != 0 || higher.Length > 0;
        break;
      }

      case H265NalUnitType.SequenceParameterSet:
        this._sequenceSets[H265SequenceParameterSet.ReadId(nal.Payload, nal.LayerId)] = nal;
        break;

      case H265NalUnitType.PictureParameterSet: {
        var set = H265PictureParameterSet.Parse(nal.Payload, nal.LayerId);
        this._pictureSets[set.Id] = set;
        break;
      }
    }
  }

  internal void Decode(H265NalUnit nal) {
    if (nal.IsSlice) {
      this._DecodeSliceSegment(nal);
      return;
    }

    switch (nal.Type) {
      case H265NalUnitType.AccessUnitDelimiter when nal.LayerId == 0:
        this.EndOfAccessUnit();
        break;

      case H265NalUnitType.EndOfSequence:
        this._FinishPicture();
        this._sequenceEnded |= nal.LayerId == 0 || (this._active != null && nal.LayerId == this._shown.Needed[0]);
        if (this._layers.TryGetValue(nal.LayerId, out var ended))
          ended.IsAtStart = true;
        break;

      case H265NalUnitType.EndOfBitstream:
        this.EndOfAccessUnit();
        this._sequenceEnded = true;
        foreach (var layer in this._layers.Values)
          layer.IsAtStart = true;
        break;
    }
  }

  /// <summary>Finishes the access unit being decoded, if any, and shows what can no longer be overtaken.</summary>
  internal void EndOfAccessUnit() {
    this._FinishPicture();
    this._lastLayerInUnit = -1;
    if (this._unit.Count == 0)
      return;

    var shown = this._unit.Values.Where(picture => picture.IsOutput && Array.IndexOf(this._shown.Output, picture.LayerId) >= 0).ToArray();
    this._sawOutputLayer |= shown.Length > 0;
    if (shown.Length == 0 && (this._shown.ShowsSubstitutes || (this._shown.StartsWithSubstitutes && !this._sawOutputLayer))) {
      var references = this._layers[this._shown.Output[0]].Layer.References;
      shown = this._unit.Values.Where(picture => picture.IsOutput && references.Contains(this._layers[picture.LayerId].Position))
        .TakeLast(1).ToArray();
    }

    var orderCount = this._unit.First().Value.PictureOrderCount;
    this._unit.Clear();
    if (shown.Length > 0)
      this._waiting.Add(new(orderCount, shown));

    while (this._waiting.Count > this._shown.MaxReorderPictures)
      this._Show();
  }

  /// <summary>Finishes the access unit and releases every picture still held for output.</summary>
  internal void Flush() {
    this.EndOfAccessUnit();
    this._ShowAll();
  }

  private void _ShowAll() {
    while (this._waiting.Count > 0)
      this._Show();
  }

  private void _Show() {
    var earliest = this._waiting.MinBy(static unit => unit.OrderCount)!;
    this._waiting.Remove(earliest);
    this._ready.Enqueue(earliest.Pictures);
  }

  private void _DecodeSliceSegment(H265NalUnit nal) {
    if (nal.Payload.Length < 2)
      throw new InvalidDataException("An H.265 slice segment ends within its header.");

    var opensPicture = (nal.Payload[0] & 0x80) != 0;
    if (opensPicture) {
      this._FinishPicture();
      if (nal.LayerId <= this._lastLayerInUnit)
        this.EndOfAccessUnit();

      this._lastLayerInUnit = nal.LayerId;
      if (nal.IsRandomAccessPoint)
        this._ActivateVideoParameterSet(nal);
    }

    if (this._active == null || !this._layers.TryGetValue(nal.LayerId, out var state)
        || Array.IndexOf(this._shown.Needed, nal.LayerId) < 0)
      return;

    if (!opensPicture && (this._frame == null || this._state != state))
      return;

    var (sps, pps) = opensPicture ? this._ParameterSetsFor(nal, state) : (state.Sequence!, this._PictureSetOf(nal));
    if (sps.Id != pps.SequenceParameterSetId)
      throw new InvalidDataException("The slices of an H.265 picture name different sequence parameter sets.");

    var header = H265SliceHeader.Parse(nal, sps, pps, this._lastIndependentHeader, this._active);
    if (opensPicture && !this._TryBeginPicture(header, state))
      return;

    if (!header.DependentSliceSegment)
      this._lastIndependentHeader = header;

    this._GatherInterLayerReferences(header, state);
    this._lists = state.References.BuildLists(header, this._frame!.Picture);
    this._frame.DecodeSliceSegment(header, this._lists);
  }

  /// <summary>Takes up the video parameter set a random access point of its lowest layer refers to.</summary>
  private void _ActivateVideoParameterSet(H265NalUnit nal) {
    if (!this._pictureSets.TryGetValue(H265SliceHeader.ReadPictureParameterSetId(nal), out var pps)
        || !this._sequenceSets.TryGetValue(pps.SequenceParameterSetId, out var sequence)
        || !this._videoSets.TryGetValue(sequence.Payload[0] >> 4, out var set)
        || set == this._active)
      return;

    var shown = select(set);
    if (shown.Needed[0] != nal.LayerId)
      return;

    this.EndOfAccessUnit();
    this._ShowAll();
    this._lastLayerInUnit = nal.LayerId;
    this._active = set;
    this._shown = shown;
    this._sawOutputLayer = false;
    this._layers.Clear();
    for (var i = 0; i < set.Layers.Count; ++i)
      this._layers.Add(set.Layers[i].Id, new(i, set.Layers[i]));

    this._sequenceEnded = true;
    this._resetPeriod = -1;
  }

  private H265PictureParameterSet _PictureSetOf(H265NalUnit nal) {
    var id = H265SliceHeader.ReadPictureParameterSetId(nal);
    return this._pictureSets.TryGetValue(id, out var pps)
      ? pps
      : throw new InvalidDataException($"An H.265 slice segment names picture parameter set {id}, which this stream has not carried.");
  }

  private (H265SequenceParameterSet, H265PictureParameterSet) _ParameterSetsFor(H265NalUnit nal, LayerState state) {
    var pps = this._PictureSetOf(nal);
    if (!this._sequenceSets.TryGetValue(pps.SequenceParameterSetId, out var source))
      throw new InvalidDataException(
        $"An H.265 picture parameter set {pps.Id} names sequence parameter set {pps.SequenceParameterSetId}, which "
        + "this stream has not carried.");

    if (state.Sequence == null || state.SequenceSource != source || nal.IsRandomAccessPoint) {
      var sequence = H265SequenceParameterSet.Parse(
        source.Payload, source.LayerId, this._active, state.Layer, id => this._layers.GetValueOrDefault(id)?.Sequence?.ScalingList);
      if (!nal.IsRandomAccessPoint && state.Sequence?.SameGeometryAs(sequence) == false)
        throw new InvalidDataException("An H.265 layer changes its picture format at a picture that is no random access point.");

      state.Sequence = sequence;
      state.SequenceSource = source;
    }

    state.PictureSet = pps;
    return (state.Sequence, pps);
  }

  /// <summary>Opens the picture a slice begins, unless it cannot be decoded from where the stream was entered.</summary>
  private bool _TryBeginPicture(H265SliceHeader header, LayerState state) {
    var nal = header.Nal;
    var isLowest = nal.LayerId == this._shown.Needed[0];
    var entersHere = false;
    if (nal.IsRandomAccessPoint)
      entersHere = this._EnterAt(header, state, isLowest);

    if (!state.IsInitialized)
      return isLowest
        ? throw new InvalidDataException("An H.265 stream of several layers was entered at a picture that is no random access point.")
        : false;

    if (state.SkipsLeading && nal.Type is H265NalUnitType.RandomAccessSkippedLeadingNonReference
          or H265NalUnitType.RandomAccessSkippedLeadingReference)
      return false;

    var orderCount = this._OrderCountOf(header, state);
    if (this._unit.Count > 0 && this._unit.First().Value.PictureOrderCount != orderCount) {
      // The unit before ended without a picture of this layer or any above it.
      this.EndOfAccessUnit();
      this._lastLayerInUnit = nal.LayerId;
    }

    if (entersHere && isLowest)
      this._ShowAll();

    state.References.ApplyReferencePictureSet(header, orderCount, entersHere);
    var borrowed = header.Pps.Multilayer.ScalingListLayer;
    this._frame = new(
      header.Sps, header.Pps, borrowed >= 0 ? this._ScalingListOf(borrowed) : null, nal.LayerId);
    this._frame.Picture.PictureOrderCount = orderCount;
    this._frame.Picture.IsOutput = header.PicOutputFlag;
    if (header.Pps.CurrentPictureReferenceEnabled)
      this._frame.Picture.Marking = H265ReferenceMarking.LongTerm;

    this._state = state;
    return true;
  }

  private H265ScalingList _ScalingListOf(int layerId) {
    var state = this._layers.GetValueOrDefault(layerId);
    return state?.PictureSet?.ScalingList ?? state?.Sequence?.ScalingList
      ?? throw new InvalidDataException($"An H.265 picture parameter set borrows the scaling lists of layer {layerId}, which has none.");
  }

  /// <summary>Applies clause F.8.1.3 to a random access point and says whether decoding of its layer begins at it.</summary>
  private bool _EnterAt(H265SliceHeader header, LayerState state, bool isLowest) {
    var nal = header.Nal;
    var breaks = nal.IsBrokenLinkAccess || (nal.IsInstantaneousRefresh && header.OpensHigherLayers);
    if (isLowest && (this._sequenceEnded || breaks)) {
      this._sequenceEnded = false;
      foreach (var layer in this._layers.Values) {
        layer.IsInitialized = false;
        layer.HasDecoded = false;
        layer.References.Clear();
      }
    } else if (!isLowest && (breaks || (state.IsAtStart && state.HasDecoded)))
      foreach (var layer in this._layers.Values) {
        if (layer != state && !layer.Layer.References.Contains(state.Position))
          continue;

        layer.References.Clear();
        if (layer == state)
          continue;

        layer.IsInitialized = false;
        layer.HasDecoded = false;
      }

    var isReachable = state.Layer.DirectReferences.All(position => this._StateAt(position).IsInitialized);
    var entersHere = nal.IsInstantaneousRefresh || nal.IsBrokenLinkAccess || state.IsAtStart || (!state.IsInitialized && isReachable);
    state.IsAtStart = false;
    state.SkipsLeading = entersHere;
    if (entersHere && isReachable)
      state.IsInitialized = true;

    return entersHere;
  }

  private LayerState _StateAt(int position) => this._layers[this._active!.Layers[position].Id];

  /// <summary>The picture order count — clause F.8.3.1, which lets all layers start counting anew together.</summary>
  private int _OrderCountOf(H265SliceHeader header, LayerState state) {
    var nal = header.Nal;
    var reset = header.OrderCountReset;
    var range = header.Sps.MaxPicOrderCntLsb;
    var lsb = header.PicOrderCntLsb;
    var opensPeriod = reset.Kind != 0 && (reset.Kind != 3 || state.ResetPeriod != reset.Period);
    if (reset.Kind != 0) {
      if (this._resetPeriod != reset.Period || (reset.Kind != 3 && this._unit.Count == 0))
        foreach (var layer in this._layers.Values)
          layer.IsShifted = false;

      this._resetPeriod = state.ResetPeriod = reset.Period;
    }

    LayerState[] affected = this._active!.OrderCountsAligned
      ? [state, .. this._layers.Values.Where(layer => layer.Layer.References.Contains(state.Position))]
      : [state];

    int orderCount;
    if (opensPeriod && !(this._active.OrderCountsAligned && state.IsShifted)) {
      this._ShowAll();
      if (state.HasDecoded) {
        var shared = reset.Kind == 3 ? reset.Lsb : lsb;
        var delta = reset.MsbCycle is { } cycle
          ? unchecked(cycle * range)
          : _HighBits(shared, state.PreviousOrderCount, range);
        if (reset.Kind == 2 || reset is { Kind: 3, IsFull: true })
          delta += shared;

        foreach (var layer in affected) {
          if (!layer.IsShifted)
            layer.References.ShiftOrderCounts(delta);
          layer.IsShifted = true;
        }
      }

      orderCount = reset.Kind switch {
        1 => lsb,
        2 => 0,
        _ => _HighBits(lsb, reset.IsFull ? 0 : reset.Lsb, range) + lsb,
      };
    } else if (reset.MsbCycle is { } cycle)
      orderCount = unchecked(cycle * range) + lsb;
    else if (!state.HasDecoded || nal.IsInstantaneousRefresh)
      orderCount = lsb;
    else
      orderCount = _HighBits(lsb, state.PreviousOrderCount, range) + lsb;

    var isAnchor = nal.TemporalId == 0 && !header.IsDiscardable && nal.IsSubLayerReference
      && nal.Type is not (H265NalUnitType.RandomAccessDecodableLeadingReference or H265NalUnitType.RandomAccessSkippedLeadingReference);
    if (isAnchor)
      foreach (var layer in affected)
        layer.PreviousOrderCount = orderCount;
    else if (reset.Kind == 3 && (!state.HasDecoded || opensPeriod))
      foreach (var layer in affected)
        layer.PreviousOrderCount = reset.IsFull ? 0 : reset.Lsb;

    return orderCount;
  }

  /// <summary><c>GetCurrMsb</c>: the high bits that put a count nearest to the one before it.</summary>
  private static int _HighBits(int lsb, int previous, int range) {
    var previousLsb = previous & (range - 1);
    var msb = previous - previousLsb;
    if (lsb < previousLsb && previousLsb - lsb >= range >> 1)
      return msb + range;

    return lsb > previousLsb && lsb - previousLsb > range >> 1 ? msb - range : msb;
  }

  /// <summary>Sorts the pictures a slice takes from lower layers by the side their view lies on — clause G.8.1.3.</summary>
  private void _GatherInterLayerReferences(H265SliceHeader header, LayerState state) {
    var near = new List<H265Picture>();
    var far = new List<H265Picture>();
    var view = state.Layer.ViewId;
    var first = this._active!.Layers[0].ViewId;
    foreach (var id in header.InterLayerReferences) {
      if (!this._interLayer.TryGetValue(id, out var picture))
        this._interLayer.Add(id, picture = this._InterLayerPicture(header, state, id));

      var reference = this._layers[id].Layer.ViewId;
      ((view <= first && view <= reference) || (view >= first && view >= reference) ? near : far).Add(picture);
    }

    state.References.InterLayerNear = [.. near];
    state.References.InterLayerFar = [.. far];
  }

  private H265Picture _InterLayerPicture(H265SliceHeader header, LayerState state, int id) {
    if (!this._unit.TryGetValue(id, out var source))
      throw new InvalidDataException(
        $"An H.265 picture of layer {header.Nal.LayerId} predicts from layer {id}, which has no picture at that time.");

    var position = this._layers[id].Position;
    var picture = H265InterLayerPicture.Derive(
      source, source.Sequence, header.Sps, header.Pps.Multilayer,
      state.Layer.PredictsSamplesFrom[position], state.Layer.PredictsMotionFrom[position]);
    if (picture == source)
      this._borrowed.Add((source, source.Marking));

    // A picture of another layer counts as a long-term reference for as long as the current one is decoded, which
    // keeps vectors into it from being scaled by a distance in time.
    picture.Marking = H265ReferenceMarking.LongTerm;
    return picture;
  }

  private void _FinishPicture() {
    this._lastIndependentHeader = null;
    if (this._frame == null)
      return;

    var frame = this._frame;
    this._frame = null;
    this._interLayer.Clear();
    try {
      frame.RefuseIfIncomplete();
      H265Deblocking.Filter(frame);
      H265SampleAdaptiveOffset.Filter(frame);
      this._state.References.Store(frame.Picture, this._lists);
    } finally {
      foreach (var (picture, marking) in this._borrowed)
        picture.Marking = marking;
      this._borrowed.Clear();
    }

    this._state.HasDecoded = true;
    this._unit[frame.Picture.LayerId] = frame.Picture;
    this.LastFinishedPicture = frame.Picture;
  }
}
