using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ApvVideo;

/// <summary>A raw Samsung Advanced Professional Video (APV) access-unit elementary stream container.</summary>
/// <remarks>
/// Splits length-prefixed APV access units (<c>u32be au_size</c> + <c>"aPv1"</c> signature +
/// Packetized Bitstream Units), extracts frame dimensions, profile, level, chroma format and bit
/// depth from primary frame <c>frame_info()</c> PBUs, and strictly rejects non-APV <c>.apv</c>
/// files such as Apac3 still images.
/// <para/>
/// Cross-checked against IETF <c>draft-lim-apv</c> and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/apvdec.c</c>.
/// </remarks>
[FormatMimeType("video/apv", "video/x-apv")]
public sealed class ApvVideoContainer : IVideoContainerReader<ApvVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal ApvVideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw APV bitstream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".apv";
  public static string[] FileExtensions => [".apv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => ApvVideoReader.LooksLikeApvStream(header) ? true : null;

  public static ApvVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => ApvVideoReader.FromSpan(data);

  public static ApvVideoContainer FromBytes(byte[] data)
    => ApvVideoReader.FromBytes(data);

  public static ApvVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("APV video file not found.", file.FullName);

    return ApvVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ApvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(ApvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return ApvVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(ApvVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(ApvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
