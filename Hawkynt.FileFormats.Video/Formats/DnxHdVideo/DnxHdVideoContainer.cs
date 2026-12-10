using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DnxHdVideo;

/// <summary>A raw Avid DNxHD / DNxHR (SMPTE ST 2019-1 / VC-3) elementary video stream container.</summary>
/// <remarks>
/// Splits concatenated VC-3 coding units using the SMPTE ST 2019-1 Annex C fixed frame-size table
/// for classic HD compression identifiers (1235–1260, including two-field interlaced frames) and
/// <c>0x600DC0DE</c> EOF-marker / header-prefix scanning for resolution-independent DNxHR streams
/// (1270–1274).
/// <para/>
/// Cross-checked against SMPTE ST 2019-1:2016 and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/dnxhddec.c</c> and <c>libavcodec/dnxhd_parser.c</c>.
/// </remarks>
[FormatMimeType("video/x-dnxhd", "video/vc3")]
public sealed class DnxHdVideoContainer : IVideoContainerReader<DnxHdVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal DnxHdVideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw VC-3 elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".dnxhd";
  public static string[] FileExtensions => [".dnxhd", ".dnxhr", ".vc3"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => DnxHdVideoReader.LooksLikeVc3Stream(header) ? true : null;

  public static DnxHdVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => DnxHdVideoReader.FromSpan(data);

  public static DnxHdVideoContainer FromBytes(byte[] data)
    => DnxHdVideoReader.FromBytes(data);

  public static DnxHdVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DNxHD/DNxHR video file not found.", file.FullName);

    return DnxHdVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DnxHdVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(DnxHdVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return DnxHdVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(DnxHdVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(DnxHdVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
