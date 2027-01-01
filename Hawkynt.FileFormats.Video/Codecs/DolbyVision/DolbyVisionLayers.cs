using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>A picture before it is composed: its decoded layers and its metadata.</summary>
internal sealed record DolbyVisionPicture(
  RawImage Base, RawChromaLocation BaseLocation, RawImage? Enhancement, RawChromaLocation EnhancementLocation, DolbyVisionRpu Rpu);

/// <summary>Decodes the layers of a stream and keeps the metadata with the picture it came with.</summary>
internal interface IDolbyVisionLayers {

  /// <summary>Takes a packet, and that of the enhancement layer where it is a track of its own.</summary>
  /// <returns>The pictures that are due, in the order they are shown.</returns>
  IEnumerable<DolbyVisionPicture> Decode(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte>? enhancement);

  /// <summary>The pictures still held back.</summary>
  IEnumerable<DolbyVisionPicture> Flush();
}
