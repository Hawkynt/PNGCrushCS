using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Codecs.H266;

/// <summary>Turns the NAL units of an H.266 stream into pictures in output order (ITU-T H.266, clauses 8.1 to 8.3 and C.5).</summary>
/// <remarks>
/// Of a stream with several layers it decodes the output layer set that has the most layers, unless the stream
/// names one itself. The pictures of each layer are put out in their own order.
/// </remarks>
internal sealed class H266Decoder {

  /// <summary>The pictures of one layer and what the decoding of the next one starts from.</summary>
  private sealed class Layer {
    internal readonly List<H266Picture> Pictures = [];
    internal bool IsEnded = true;
    internal bool HasStarted;

    /// <summary>Whether the pictures before the sequence start are missing, so what refers to them cannot be shown.</summary>
    internal bool IsWithoutPast;
    internal long RecoveryPoc = long.MinValue;
    internal int PreviousPoc;
  }

  private readonly H266Vps?[] _videoSets = new H266Vps?[16];
  private readonly H266Sps?[] _sequenceSets = new H266Sps?[16];
  private readonly H266NalUnit?[] _pictureSetUnits = new H266NalUnit?[64];
  private readonly H266Pps?[] _pictureSets = new H266Pps?[64];
  private readonly H266AlfSet?[] _alfSets = new H266AlfSet?[8];
  private readonly H266LumaMappingSet?[] _mappingSets = new H266LumaMappingSet?[8];
  private readonly H266ScalingSet?[] _scalingSets = new H266ScalingSet?[8];

  private readonly Dictionary<int, Layer> _layers = [];
  private readonly Queue<H266Picture> _ready = [];
  private readonly H266PictureDecoder _pictureDecoder = new();

  /// <summary>The pictures of the current access unit by layer, which higher layers may refer to.</summary>
  private readonly Dictionary<int, H266Picture> _unitPictures = [];
  private int _lastLayer = -1;
  private int _lastLsb = -1;

  private int _wantedLayerSet = -1;
  private int _highestSublayer = int.MaxValue;

  // The picture being decoded.
  private H266Picture? _picture;
  private H266PictureHeader? _header;
  private Layer? _layer;
  private bool _isSkipped;

  /// <summary>Decodes the units of one or more whole access units.</summary>
  /// <param name="tag">Handed on with each picture of the units.</param>
  internal void Decode(IReadOnlyList<H266NalUnit> units, long tag = 0) {
    try {
      for (var i = 0; i < units.Count; ++i)
        this._Decode(units, i, tag);

      this._FinishPicture();
    } catch {
      if (this._picture != null)
        this._layer?.Pictures.Remove(this._picture);

      this._picture = null;
      this._header = null;

      // What follows would refer to the lost picture, so it waits for the next one that starts a sequence.
      foreach (var layer in this._layers.Values) {
        layer.IsEnded = true;
        layer.HasStarted = false;
      }

      throw;
    }
  }

  /// <summary>Hands out every picture still waiting; the stream has ended.</summary>
  internal void Flush() {
    foreach (var layer in this._layers.Values) {
      while (this._TryBump(layer)) { }

      layer.Pictures.Clear();
      layer.IsEnded = true;
      layer.HasStarted = false;
    }
  }

  internal bool TryTakePicture(out H266Picture picture) => this._ready.TryDequeue(out picture!);

  /// <summary>The highest layer that is put out, or -1 while every layer is on its own.</summary>
  internal int HighestOutputLayer { get; private set; } = -1;

  private void _Decode(IReadOnlyList<H266NalUnit> units, int index, long tag) {
    var unit = units[index];
    if (unit.TemporalId > this._highestSublayer && (unit.IsSlice || unit.Type == H266NalUnitType.PictureHeader))
      return;

    switch (unit.Type) {
      case H266NalUnitType.OperatingPoint:
        this._ReadOperatingPoint(unit);
        break;
      case H266NalUnitType.VideoParameterSet:
        this._FinishPicture();
        var video = H266Vps.Read(unit);
        this._videoSets[video.Id] = video;
        break;
      case H266NalUnitType.SequenceParameterSet:
        this._FinishPicture();
        this._StoreSequenceSet(unit);
        break;
      case H266NalUnitType.PictureParameterSet:
        this._FinishPicture();
        var id = new H266BitReader(unit.Payload).Int(6);
        if (this._pictureSetUnits[id] is { } known && known.Payload.AsSpan().SequenceEqual(unit.Payload))
          break;

        this._pictureSetUnits[id] = unit;
        this._pictureSets[id] = null;
        break;
      case H266NalUnitType.PrefixAdaptationParameterSet or H266NalUnitType.SuffixAdaptationParameterSet:
        this._ReadAdaptationSet(unit);
        break;
      case H266NalUnitType.PictureHeader:
        this._FinishPicture();
        this._header = H266PictureHeader.Read(new(unit.Payload), this._PictureSet);
        break;
      case H266NalUnitType.AccessUnitDelimiter:
        this._FinishPicture();
        this._EndUnit();
        break;
      case H266NalUnitType.EndOfSequence:
        this._FinishPicture();
        if (this._layers.TryGetValue(unit.LayerId, out var layer))
          layer.IsEnded = true;
        break;
      case H266NalUnitType.EndOfBitstream:
        this._FinishPicture();
        foreach (var each in this._layers.Values)
          each.IsEnded = true;
        break;
      default:
        if (unit.IsSlice)
          this._DecodeSlice(units, index, tag);
        break;
    }
  }

  // ---- Parameter sets ----

  private void _ReadOperatingPoint(H266NalUnit unit) {
    var reader = new H266BitReader(unit.Payload);
    var hasLayerSet = reader.Flag();
    var hasSublayer = reader.Flag();
    if (hasLayerSet)
      this._wantedLayerSet = reader.Ue(256, "opi_ols_idx");
    if (hasSublayer)
      this._highestSublayer = Math.Max(0, reader.Int(3) - 1);
  }

  private void _StoreSequenceSet(H266NalUnit unit) {
    var set = H266Sps.Read(unit);
    if (this._sequenceSets[set.Id] is { } known && known.Payload.AsSpan().SequenceEqual(set.Payload))
      return;

    this._sequenceSets[set.Id] = set;
    for (var i = 0; i < this._pictureSets.Length; ++i)
      if (this._pictureSets[i]?.Sps.Id == set.Id)
        this._pictureSets[i] = null;
  }

  private H266Pps _PictureSet(int id) {
    if (this._pictureSets[id] is { } known)
      return known;

    var unit = this._pictureSetUnits[id] ?? throw new InvalidDataException($"An H.266 picture names picture parameter set {id}, which is missing.");
    var sequence = H266Pps.ReadSpsId(unit);
    return this._pictureSets[id] = H266Pps.Read(
      unit, this._sequenceSets[sequence] ?? throw new InvalidDataException($"An H.266 picture names sequence parameter set {sequence}, which is missing."));
  }

  private void _ReadAdaptationSet(H266NalUnit unit) {
    var reader = new H266BitReader(unit.Payload);
    var type = (H266AdaptationSetType)reader.Int(3);
    var id = reader.Int(5);
    var hasChroma = reader.Flag();
    if (id >= 8)
      return;

    switch (type) {
      case H266AdaptationSetType.AdaptiveLoopFilter:
        this._alfSets[id] = H266AlfSet.Read(reader, hasChroma);
        break;
      case H266AdaptationSetType.LumaMapping:
        this._mappingSets[id] = H266LumaMappingSet.Read(reader, hasChroma);
        break;
      case H266AdaptationSetType.ScalingList:
        this._scalingSets[id] = H266ScalingSet.Read(reader, hasChroma);
        break;
    }
  }

  private static T _Need<T>(T?[] sets, int id) where T : class
    => sets[id] ?? throw new InvalidDataException($"An H.266 picture names adaptation parameter set {id}, which is missing.");

  // ---- Pictures ----

  private void _DecodeSlice(IReadOnlyList<H266NalUnit> units, int index, long tag) {
    var unit = units[index];
    if (unit.Payload.Length == 0)
      throw new InvalidDataException("An H.266 slice is empty.");

    if (unit.Payload[0] >> 7 != 0)
      this._FinishPicture();

    var slice = H266SliceHeader.Read(unit, this._header, this._PictureSet);
    if (this._picture == null && !this._isSkipped) {
      this._header = slice.Picture;
      if (slice.Picture.Pps.HasMixedNalUnitTypes)
        this._isSkipped = !this._TryBeginPicture(unit, _MixedType(units, index), slice, tag);
      else
        this._isSkipped = !this._TryBeginPicture(unit, unit.Type, slice, tag);
    }

    if (this._isSkipped)
      return;

    var picture = this._picture!;
    if (unit.LayerId != picture.LayerId)
      throw new InvalidDataException("An H.266 slice belongs to another layer than its picture.");

    var sps = picture.Sps;
    var alf = slice.Alf;
    this._pictureDecoder.Decode(
      new() {
        Header = slice,
        References = this._FindReferences(slice, false),
        Weights = slice.Weights,
        LumaSets = [.. alf.LumaSets.Select(id => _Need(this._alfSets, id))],
        ChromaSet = alf.HasChroma[0] || alf.HasChroma[1] ? _Need(this._alfSets, alf.ChromaSet) : null,
        CrossSets = [
          alf.HasCross[0] ? _Need(this._alfSets, alf.CrossSets[0]) : null,
          alf.HasCross[1] ? _Need(this._alfSets, alf.CrossSets[1]) : null,
        ],
      },
      unit.Payload);
  }

  /// <summary>What a picture is whose slices have several NAL unit types (clause 7.4.3.5).</summary>
  private static H266NalUnitType _MixedType(IReadOnlyList<H266NalUnit> units, int first) {
    var result = H266NalUnitType.Trail;
    for (var i = first; i < units.Count; ++i) {
      if (!units[i].IsSlice || units[i].LayerId != units[first].LayerId)
        continue;
      if (i > first && (units[i].Payload.Length == 0 || units[i].Payload[0] >> 7 != 0))
        break;

      if (units[i].Type is not (H266NalUnitType.Rasl or H266NalUnitType.Radl))
        return H266NalUnitType.Trail;
      if (units[i].Type == H266NalUnitType.Rasl)
        result = H266NalUnitType.Rasl;
    }

    return result;
  }

  /// <returns>Whether the picture is one to decode.</returns>
  private bool _TryBeginPicture(H266NalUnit unit, H266NalUnitType type, H266SliceHeader slice, long tag) {
    var header = slice.Picture;
    var sps = header.Sps;
    var video = sps.VpsId == 0 ? null : this._videoSets[sps.VpsId];
    var isOutput = this._IsWanted(video, unit.LayerId, out var isDecoded);
    if (!isDecoded)
      return false;

    if (!this._layers.TryGetValue(unit.LayerId, out var layer))
      this._layers.Add(unit.LayerId, layer = new());

    var isIdr = type is H266NalUnitType.IdrWithRadl or H266NalUnitType.IdrNoLeading;
    var isStart = isIdr || (type is H266NalUnitType.Cra or H266NalUnitType.Gdr && layer.IsEnded);
    if (!isStart && !layer.HasStarted)
      return false;
    if (type == H266NalUnitType.Rasl && layer.IsWithoutPast)
      return false;

    if (unit.LayerId <= this._lastLayer || header.PocLsb != this._lastLsb)
      this._EndUnit();

    this._lastLayer = unit.LayerId;
    this._lastLsb = header.PocLsb;
    var poc = this._FindPoc(video, unit.LayerId, header, layer, isStart);
    if (isStart) {
      layer.IsWithoutPast = !isIdr || type == H266NalUnitType.IdrNoLeading;
      layer.RecoveryPoc = type == H266NalUnitType.Gdr ? (long)poc + header.RecoveryCount : long.MinValue;
    } else if (type == H266NalUnitType.Cra)
      layer.IsWithoutPast = false;

    layer.IsEnded = false;
    layer.HasStarted = true;
    if (unit.TemporalId == 0 && header.IsReference && type is not (H266NalUnitType.Rasl or H266NalUnitType.Radl))
      layer.PreviousPoc = poc;

    if (isStart) {
      while (!slice.IsNoOutputOfPriorPictures && this._TryBump(layer)) { }

      layer.Pictures.Clear();
    } else if (layer.Pictures.Exists(p => p.Poc == poc && !p.IsSubstitute))
      throw new InvalidDataException($"Two pictures of an H.266 sequence have the picture order count {poc}.");

    var picture = new H266Picture(header.Pps) {
      Poc = poc,
      LayerId = unit.LayerId,
      IsReference = true,
      Tag = tag,
      IsWaitingForOutput = false,
    };
    this._picture = picture;
    this._layer = layer;
    this._pictureDecoder.Begin(
      picture, header,
      header.HasLumaMapping ? _Need(this._mappingSets, header.LumaMappingSet) : null,
      header.HasScalingLists ? _Need(this._scalingSets, header.ScalingListSet) : null);
    this._FindReferences(slice, true);
    this._MakeRoom(layer, sps);
    layer.Pictures.Add(picture);
    this._unitPictures[unit.LayerId] = picture;
    this._isShown = isOutput && header.IsOutput && poc >= layer.RecoveryPoc;
    if (poc >= layer.RecoveryPoc)
      layer.RecoveryPoc = long.MinValue;

    return true;
  }

  private bool _isShown;

  /// <summary>Whether the output layer set of the sequence contains and puts out a layer (clause 8.1.1).</summary>
  private bool _IsWanted(H266Vps? video, int layerId, out bool isDecoded) {
    isDecoded = true;
    if (video == null || video.LayerIds.Length == 1)
      return true;

    var set = this._wantedLayerSet;
    if (set < 0 || set >= video.LayersOfSet.Length) {
      var best = -1;
      for (var i = 0; i < video.LayersOfSet.Length; ++i) {
        var score = 64 * System.Numerics.BitOperations.PopCount(video.LayersOfSet[i])
          + System.Numerics.BitOperations.PopCount(video.OutputLayersOfSet[i]);
        if (score <= best)
          continue;

        best = score;
        set = i;
      }
    }

    this.HighestOutputLayer = video.LayerIds[Math.Min(video.LayerIds.Length - 1, System.Numerics.BitOperations.Log2(video.OutputLayersOfSet[set] | 1))];
    var index = Array.IndexOf(video.LayerIds, layerId);
    isDecoded = index >= 0 && (video.LayersOfSet[set] >> index & 1) != 0;
    return isDecoded && (video.OutputLayersOfSet[set] >> index & 1) != 0;
  }

  private void _EndUnit() {
    this._unitPictures.Clear();
    this._lastLayer = this._lastLsb = -1;
  }

  /// <summary>The picture order count (clause 8.3.1).</summary>
  private int _FindPoc(H266Vps? video, int layerId, H266PictureHeader header, Layer layer, bool isStart) {
    if (video != null && Array.IndexOf(video.LayerIds, layerId) is >= 0 and var index)
      foreach (var reference in video.DirectReferences[index])
        if (this._unitPictures.TryGetValue(video.LayerIds[reference], out var lower))
          return lower.Poc;

    var range = 1 << header.Sps.PocLsbBits;
    var lsb = header.PocLsb;
    if (header.PocMsbCycle >= 0)
      return unchecked(header.PocMsbCycle * range + lsb);
    if (isStart)
      return lsb;

    var previousLsb = layer.PreviousPoc & (range - 1);
    var msb = layer.PreviousPoc - previousLsb;
    if (lsb < previousLsb && previousLsb - lsb >= range / 2)
      msb += range;
    else if (lsb > previousLsb && lsb - previousLsb > range / 2)
      msb -= range;

    return msb + lsb;
  }

  private void _FinishPicture() {
    this._header = null;
    this._isSkipped = false;
    if (this._picture is not { } picture)
      return;

    if (!this._pictureDecoder.IsComplete)
      throw new InvalidDataException($"Parts of the H.266 picture {picture.Poc} are missing.");

    this._pictureDecoder.Finish();
    this._picture = null;
    this._Store(picture);
  }

  // ---- Reference pictures (clauses 8.3.2 and 8.3.3) ----

  private H266Reference[][] _FindReferences(H266SliceHeader slice, bool isFirst) {
    var current = this._picture!;
    var layer = this._layer!;
    var sps = current.Sps;
    var result = new H266Reference[2][];
    var used = isFirst ? new HashSet<H266Picture>() : null;
    var range = 1 << sps.PocLsbBits;
    for (var list = 0; list < 2; ++list) {
      var entries = slice.Lists.Lists[list].Entries;
      var active = slice.ActiveReferences[list];
      result[list] = new H266Reference[active];
      var basis = current.Poc;
      for (var i = 0; i < entries.Length; ++i) {
        var entry = entries[i];
        H266Picture? picture;
        var poc = current.Poc;
        if (entry.Kind == H266ReferenceKind.InterLayer) {
          picture = this._LowerLayer(current, entry.Value);
          if (picture == null) {
            if (i < active)
              throw new InvalidDataException("An H.266 picture refers to a layer that is missing.");

            continue;
          }
        } else {
          if (entry.Kind == H266ReferenceKind.ShortTerm) {
            poc = basis = unchecked(basis + entry.Value);
            picture = layer.Pictures.Find(p => p != current && p.IsReference && p.Poc == poc);
          } else if (slice.Lists.LongTermCycle[list][i] is >= 0 and var cycle) {
            poc = unchecked((int)(current.Poc - cycle * range - (current.Poc & (range - 1)) + slice.Lists.LongTermLsb[list][i]));
            picture = layer.Pictures.Find(p => p != current && p.IsReference && p.Poc == poc);
          } else {
            poc = slice.Lists.LongTermLsb[list][i];
            picture = layer.Pictures.Find(p => p != current && p.IsReference && (p.Poc & (range - 1)) == poc);
          }

          if (picture == null) {
            // Something grey stands in for what the stream lost or never had (clause 8.3.4).
            picture = new(current.Pps) { Poc = poc, LayerId = current.LayerId, IsReference = true, IsSubstitute = true };
            picture.FillGrey();
            layer.Pictures.Add(picture);
          }

          used?.Add(picture);
        }

        if (i < active)
          result[list][i] = _Refer(current, picture, poc, entry.Kind != H266ReferenceKind.ShortTerm);
      }

      if (active > entries.Length)
        throw new InvalidDataException("An H.266 slice uses more reference pictures than its list has.");
    }

    if (used != null)
      foreach (var picture in layer.Pictures)
        picture.IsReference = picture == current || used.Contains(picture);

    if (!slice.IsIntra && slice.Picture.HasTemporalMvp) {
      var list = result[slice.IsCollocatedFromFirst ? 0 : 1];
      if (slice.CollocatedEntry >= list.Length || list[slice.CollocatedEntry] is not { IsScaled: false } collocated
          || collocated.Picture.Sps.CtbLog2 != sps.CtbLog2)
        throw new InvalidDataException("An H.266 slice takes motion from a picture of another size.");
    }

    return result;
  }

  private H266Picture? _LowerLayer(H266Picture current, int index) {
    var video = this._videoSets[current.Sps.VpsId];
    var layer = video == null ? -1 : Array.IndexOf(video.LayerIds, current.LayerId);
    return layer >= 0 && index < video!.DirectReferences[layer].Length
           && this._unitPictures.TryGetValue(video.LayerIds[video.DirectReferences[layer][index]], out var picture)
      ? picture
      : null;
  }

  private static H266Reference _Refer(H266Picture current, H266Picture picture, int poc, bool isLongTerm) {
    if (picture.Sps.ChromaFormat != current.Sps.ChromaFormat || picture.Sps.BitDepth != current.Sps.BitDepth)
      throw new InvalidDataException("An H.266 picture refers to one with other samples.");

    var isScaled = picture.Pps.Width != current.Pps.Width || picture.Pps.Height != current.Pps.Height
      || picture.Pps.Scaling != current.Pps.Scaling || picture.Sps.SubpictureCount != current.Sps.SubpictureCount;
    if (!isScaled)
      return new() { Picture = picture, Poc = poc, IsLongTerm = isLongTerm, ScaleX = 1 << 14, ScaleY = 1 << 14 };

    if (2 * current.ScalingWidth < picture.ScalingWidth || 2 * current.ScalingHeight < picture.ScalingHeight
        || current.ScalingWidth > 8 * picture.ScalingWidth || current.ScalingHeight > 8 * picture.ScalingHeight)
      throw new InvalidDataException("An H.266 picture refers to one of a size too far from its own.");

    return new() {
      Picture = picture,
      Poc = poc,
      IsLongTerm = isLongTerm,
      IsScaled = true,
      ScaleX = ((picture.ScalingWidth << 14) + (current.ScalingWidth >> 1)) / current.ScalingWidth,
      ScaleY = ((picture.ScalingHeight << 14) + (current.ScalingHeight >> 1)) / current.ScalingHeight,
    };
  }

  // ---- The decoded picture buffer (clause C.5.2) ----

  private void _MakeRoom(Layer layer, H266Sps sps) {
    _RemoveUnused(layer);
    var size = this._BufferLimits(sps).Pictures;
    while (layer.Pictures.Count >= size && this._TryBump(layer))
      _RemoveUnused(layer);
  }

  private static void _RemoveUnused(Layer layer) => layer.Pictures.RemoveAll(static p => !p.IsReference && !p.IsWaitingForOutput);

  /// <summary>The sizes a sequence states; dependent layers leave them to the video parameter set, so the largest others count.</summary>
  private (int Pictures, int Reordered, int Latency) _BufferLimits(H266Sps sps) {
    if (!sps.HasDpbParameters) {
      var others = this._sequenceSets.Where(s => s is { HasDpbParameters: true } && s.VpsId == sps.VpsId).ToArray();
      return others.Length == 0 ? (16, 15, 0) : (others.Max(s => s!.MaxDecodedPictures), others.Max(s => s!.MaxReorderPictures), 0);
    }

    return (sps.MaxDecodedPictures, sps.MaxReorderPictures, sps.MaxLatencyIncrease == 0 ? 0 : sps.MaxReorderPictures + sps.MaxLatencyIncrease - 1);
  }

  private void _Store(H266Picture picture) {
    var layer = this._layer!;
    var (_, reordered, latency) = this._BufferLimits(picture.Sps);
    picture.IsWaitingForOutput = this._isShown;
    if (this._isShown)
      foreach (var other in layer.Pictures)
        if (other.IsWaitingForOutput && other.Poc > picture.Poc)
          ++other.Latency;

    while (layer.Pictures.Count(static p => p.IsWaitingForOutput) > reordered
           || (latency > 0 && layer.Pictures.Exists(p => p.IsWaitingForOutput && p.Latency >= latency)))
      this._TryBump(layer);
  }

  /// <summary>Puts out the picture that comes first.</summary>
  private bool _TryBump(Layer layer) {
    H266Picture? first = null;
    foreach (var picture in layer.Pictures)
      if (picture.IsWaitingForOutput && (first == null || picture.Poc < first.Poc))
        first = picture;

    if (first == null)
      return false;

    first.IsWaitingForOutput = false;
    this._ready.Enqueue(first);
    return true;
  }
}
