using System;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>
/// What a container says about a Dolby Vision stream: the content of a <c>dvcC</c>, <c>dvvC</c> or <c>dvwC</c> box, or
/// of the Matroska block addition mapping of the same name.
/// </summary>
/// <param name="Profile">The Dolby Vision profile.</param>
/// <param name="Level">The Dolby Vision level.</param>
/// <param name="HasMetadata">Whether the stream carries the per-picture metadata.</param>
/// <param name="HasEnhancementLayer">Whether the stream carries an enhancement layer.</param>
/// <param name="HasBaseLayer">Whether the stream carries the base layer.</param>
/// <param name="CompatibilityId">What the base layer is without Dolby Vision; zero where it is nothing a plain player can show.</param>
internal sealed record DolbyVisionConfiguration(
  int Profile, int Level, bool HasMetadata, bool HasEnhancementLayer, bool HasBaseLayer, int CompatibilityId) {

  private static readonly string[] _SampleEntries = ["hvc1", "hev1", "dvh1", "dvhe", "av01", "dav1"];
  private static readonly string[] _Boxes = ["dvcC", "dvvC", "dvwC"];

  /// <summary>Whether the base layer shown on its own has wrong colours.</summary>
  internal bool NeedsComposition => this.HasBaseLayer && (this.Profile == 5 || this.CompatibilityId == 0 && this.Profile is 8 or 10);

  /// <summary>The configuration a container gives a stream, or null where it gives none.</summary>
  internal static DolbyVisionConfiguration? Find(MediaStreamInfo stream) {
    foreach (var name in _Boxes)
      if (FindRecord(stream, name) is { } record)
        return Parse(record.Span);

    return null;
  }

  /// <summary>The content of a configuration box out of the sample entry of an ISO media file or beside a Matroska track.</summary>
  internal static ReadOnlyMemory<byte>? FindRecord(MediaStreamInfo stream, string name) {
    if (stream.CodecPrivateAdditions.TryGetValue(name, out var addition))
      return addition;

    foreach (var coding in _SampleEntries)
      if (Mj2Container.SampleEntryBox(stream.CodecPrivateData.Span, name, coding) is { } box)
        return box;

    return null;
  }

  /// <summary>Reads a record, or answers null where it is too short to be one.</summary>
  internal static DolbyVisionConfiguration? Parse(ReadOnlySpan<byte> record) {
    if (record.Length < 4)
      return null;

    var fields = (record[2] << 8) | record[3];
    return new(
      fields >> 9, (fields >> 3) & 0x3F, (fields & 4) != 0, (fields & 2) != 0, (fields & 1) != 0,
      // Records of the first version end here and say nothing about compatibility.
      record.Length > 4 ? record[4] >> 4 : 0);
  }
}
