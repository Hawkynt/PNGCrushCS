using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using FileFormat.Codecs.H265;
using FileFormat.Core;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>
/// The layers of an H.265 stream: the base layer in ordinary NAL units, the enhancement layer wrapped in units of type 63
/// or in a track of its own, the metadata in units of type 62.
/// </summary>
internal sealed class DolbyVisionHevcLayers : IDolbyVisionLayers {

  private const H265NalUnitType _METADATA = (H265NalUnitType)62;
  private const H265NalUnitType _ENHANCEMENT = (H265NalUnitType)63;

  /// <summary>What came with a picture in its packet.</summary>
  private sealed record _Companions(DolbyVisionRpu? Rpu, H265Picture? Enhancement);

  private readonly H265PacketReader _packets;
  private readonly H265PacketReader? _enhancementPackets;
  private readonly H265StreamDecoder _base = new();
  private readonly H265StreamDecoder _enhancement = new();
  private readonly DolbyVisionRpuReader _metadata = new();

  // Pictures leave the decoder in another order than they enter it, and some never do.
  private readonly ConditionalWeakTable<H265Picture, _Companions> _companions = [];
  private DolbyVisionRpu? _lastRpu;

  internal DolbyVisionHevcLayers(MediaStreamInfo stream, MediaStreamInfo? enhancement) {
    this._packets = new(stream);
    this._base.Decode(this._packets.ParameterSets);
    if (enhancement != null) {
      this._enhancementPackets = new(enhancement);
      this._enhancement.Decode(this._enhancementPackets.ParameterSets);
    } else if (DolbyVisionConfiguration.FindRecord(stream, "hvcE") is { } record)
      this._enhancement.Decode((H265DecoderConfiguration.TryParse(record)?.ParameterSets ?? []).Select(static set => H265NalReader.Parse(set)));
  }

  public IEnumerable<DolbyVisionPicture> Decode(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte>? enhancement) {
    var units = this._packets.Split(packet);
    var upper = this._enhancementPackets != null && enhancement is { } data
      ? this._enhancementPackets.Split(data)
      : [.. units.Where(static unit => unit.Type == _ENHANCEMENT).Select(static unit => unit.Unwrap())];

    // The metadata of the base view is the one that counts; further views have their own.
    var metadata = units.Concat(upper).LastOrDefault(static unit => unit is { Type: _METADATA, LayerId: 0 });

    var upperPicture = _DecodeOne(this._enhancement, upper);
    while (this._enhancement.TryTakePicture(out _, out _)) {
      // They are shown with the base layer picture of their packet, whatever their own order.
    }

    var picture = _DecodeOne(this._base, units);
    if (metadata != null)
      this._lastRpu = this._metadata.ReadNalPayload(metadata.Payload);
    if (picture != null)
      this._companions.Add(picture, new(this._lastRpu, upperPicture));

    return this._Take();
  }

  public IEnumerable<DolbyVisionPicture> Flush() {
    this._base.Flush();
    return this._Take();
  }

  /// <summary>Decodes an access unit and returns its picture, or null where it holds none or one that is skipped.</summary>
  private static H265Picture? _DecodeOne(H265StreamDecoder decoder, IReadOnlyList<H265NalUnit> units) {
    var before = decoder.LastFinishedPicture;
    decoder.Decode(units);
    decoder.EndOfAccessUnit();
    return ReferenceEquals(decoder.LastFinishedPicture, before) ? null : decoder.LastFinishedPicture;
  }

  private IEnumerable<DolbyVisionPicture> _Take() {
    while (this._base.TryTakePicture(out var picture, out var sequence)) {
      if (!this._companions.TryGetValue(picture, out var companions) || companions.Rpu is not { } rpu)
        throw new InvalidDataException("This Dolby Vision picture came without metadata, and so did every one before it.");

      var upper = companions.Enhancement;
      yield return new(
        H265StreamDecoder.ToPlanarImage(picture, sequence), sequence.ChromaLocation,
        upper != null && rpu.Mapping.NeedsEnhancementLayer ? H265StreamDecoder.ToPlanarImage(upper, upper.Sequence) : null,
        upper?.Sequence.ChromaLocation ?? RawChromaLocation.Left, rpu);
    }
  }
}
