using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Av1AnnexB;

/// <summary>An AV1 Annex B length-delimited bitstream container (<c>temporal_unit_size</c> / <c>frame_unit_size</c> / <c>obu_length</c>).</summary>
/// <remarks>
/// Reads length-delimited AV1 temporal units where OBUs omit <c>obu_has_size_field</c>, re-framing
/// each temporal unit into canonical low-overhead OBUs matching <c>ffmpeg -f av1</c>. Detection is
/// strictly disjoint from <see cref="FileFormat.Av1Video.Av1VideoContainer"/> (low-overhead
/// <c>.obu</c>, which opens with <c>0x12 0x00</c>).
/// <para/>
/// Cross-checked against the AV1 Bitstream &amp; Decoding Process Specification Annex B and
/// FFmpeg's LGPL-2.1-or-later <c>libavformat/av1dec.c</c>.
/// </remarks>
[FormatMimeType("video/AV1", "video/av1", "video/x-av1")]
[FormatDetectionPriority(-1)]
public sealed class Av1AnnexBContainer : IVideoContainerReader<Av1AnnexBContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Av1AnnexBContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw AV1 Annex B bitstream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".av1";
  public static string[] FileExtensions => [".av1", ".obu"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Av1AnnexBReader.LooksLikeAnnexB(header) ? true : null;

  public static Av1AnnexBContainer FromSpan(ReadOnlySpan<byte> data)
    => Av1AnnexBReader.FromSpan(data);

  public static Av1AnnexBContainer FromBytes(byte[] data)
    => Av1AnnexBReader.FromBytes(data);

  public static Av1AnnexBContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AV1 Annex B file not found.", file.FullName);

    return Av1AnnexBReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Av1AnnexBContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Av1AnnexBContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Av1AnnexBReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Av1AnnexBContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Av1AnnexBContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
