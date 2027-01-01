using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.H265;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>
/// Cuts the packets of an H.265 stream into NAL units the way its container wrote them, and reads the parameter sets
/// the container keeps beside them.
/// </summary>
/// <remarks>
/// An ISO media file hands over its whole sample entry, in which <c>hvcC</c> describes the base layer and <c>lhvC</c>
/// those above it; Matroska hands over the content of <c>hvcC</c> alone; a byte stream has neither.
/// </remarks>
internal sealed class H265PacketReader {

  private static readonly string[] _SampleEntries = ["hvc1", "hev1", "hvc2", "hev2", "dvh1", "dvhe"];

  private readonly H265DecoderConfiguration? _configuration;

  internal H265PacketReader(MediaStreamInfo stream) {
    var data = stream.CodecPrivateData;
    var coding = Array.Find(_SampleEntries, name => Mj2Container.SampleEntryBox(data.Span, "hvcC", name) != null);
    this.Configuration = coding == null ? data : Mj2Container.SampleEntryBox(data.Span, "hvcC", coding);
    this._configuration = H265DecoderConfiguration.TryParse(this.Configuration);

    IEnumerable<byte[]> sets = this._configuration?.ParameterSets ?? [];
    if (coding != null && Mj2Container.SampleEntryBox(data.Span, "lhvC", coding) is { } higher)
      sets = sets.Concat(H265DecoderConfiguration.ParseHigherLayers(higher));

    this.ParameterSets = [.. sets.Select(static set => H265NalReader.Parse(set))];
  }

  /// <summary>The configuration record of the base layer, or what the container stated instead of one.</summary>
  internal ReadOnlyMemory<byte> Configuration { get; }

  /// <summary>The parameter sets and messages that belong before the first packet.</summary>
  internal IReadOnlyList<H265NalUnit> ParameterSets { get; }

  internal IReadOnlyList<H265NalUnit> Split(ReadOnlyMemory<byte> data) {
    if (this._configuration != null)
      return H265NalReader.SplitLengthPrefixed(data, this._configuration.LengthSize);

    if (data.Length > 0 && !H265NalReader.LooksLikeAnnexB(data.Span))
      throw new InvalidDataException(
        "This H.265 packet begins with neither a start code nor a length prefix this decoder could learn the size "
        + "of: the container stated no HEVCDecoderConfigurationRecord, so the packets were expected to be in the "
        + "Annex B byte stream format, and this one is not. The stream is length-prefixed and its configuration "
        + "record is missing.");

    return H265NalReader.SplitAnnexB(data);
  }
}
