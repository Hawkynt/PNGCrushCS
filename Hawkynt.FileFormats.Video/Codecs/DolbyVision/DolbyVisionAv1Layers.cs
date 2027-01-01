using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using FileFormat.Avif.Codec;
using FileFormat.Core;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>The base layer of an AV1 stream with the metadata its temporal units carry. AV1 has no enhancement layer.</summary>
internal sealed class DolbyVisionAv1Layers : IDolbyVisionLayers {

  /// <summary>The <c>metadata_type</c> of messages after ITU-T T.35.</summary>
  private const byte _T35 = 4;

  private readonly Av1Decoder _decoder = new();
  private readonly DolbyVisionRpuReader _metadata = new();
  private DolbyVisionRpu? _lastRpu;

  internal DolbyVisionAv1Layers(MediaStreamInfo stream) => Av1VideoDecoder.OpenWith(this._decoder, stream);

  public IEnumerable<DolbyVisionPicture> Decode(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte>? enhancement) {
    var (data, offset) = MemoryMarshal.TryGetArray(packet, out var segment) ? (segment.Array!, segment.Offset) : (packet.ToArray(), 0);
    var pictures = this._decoder.Decode(data, offset, packet.Length);
    foreach (var unit in Av1ObuParser.ParseObus(data, offset, packet.Length))
      if (unit.Type == Av1ObuType.Metadata && data.AsSpan(unit.PayloadOffset, unit.PayloadSize) is [_T35, .. var message])
        this._lastRpu = this._metadata.ReadT35Message(message) ?? this._lastRpu;

    if (pictures.Count == 0)
      return [];
    if (this._lastRpu is not { } rpu)
      throw new InvalidDataException("This Dolby Vision picture came without metadata, and so did every one before it.");

    var image = Av1VideoDecoder.ToRawImage(pictures[^1]);
    return [new(image, image.ColorInfo?.ChromaLocation ?? RawChromaLocation.Left, null, RawChromaLocation.Left, rpu)];
  }

  public IEnumerable<DolbyVisionPicture> Flush() => [];
}
