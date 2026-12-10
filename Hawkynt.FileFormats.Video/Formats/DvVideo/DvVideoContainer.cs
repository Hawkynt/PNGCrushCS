using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Core;

namespace FileFormat.DvVideo;

/// <summary>A raw DV (IEC 61834 / SMPTE 314M / SMPTE 370M) DIF elementary stream container.</summary>
/// <remarks>
/// Splits concatenated fixed-size DV DIF frames (DV25 120,000 / 144,000 bytes, DVCPRO50 240,000 /
/// 288,000 bytes, DVCPRO HD 240,000 / 288,000 / 480,000 / 576,000 bytes), extracts embedded PCM
/// audio from audio DIF blocks (16-bit linear and 12-bit nonlinear at 48 / 44.1 / 32 kHz), and
/// reads subcode timecode and VAUX/AAUX recording date/time metadata.
/// <para/>
/// Cross-checked against IEC 61834-2, SMPTE 314M/370M and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/dv.c</c>.
/// </remarks>
[FormatMimeType("video/DV", "video/dv", "video/x-dv")]
public sealed class DvVideoContainer : IVideoContainerReader<DvVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal DvVideoContainer(
    ReadOnlyMemory<byte> data,
    DvProfile profile,
    MediaStreamInfo[] streams,
    VideoMetadata metadata,
    bool hasAudio) {
    this.Data = data;
    this.Profile = profile;
    this._streams = streams;
    this._metadata = metadata;
    this.HasAudio = hasAudio;
  }

  /// <summary>The raw DV DIF stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>The DV profile identified from the first DIF frame.</summary>
  internal DvProfile Profile { get; }

  /// <summary>Whether the stream carries embedded audio DIF blocks.</summary>
  public bool HasAudio { get; }

  public static string PrimaryExtension => ".dv";
  public static string[] FileExtensions => [".dv", ".dif"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => DvVideoReader.LooksLikeDvStream(header) ? true : null;

  public static DvVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => DvVideoReader.FromSpan(data);

  public static DvVideoContainer FromBytes(byte[] data)
    => DvVideoReader.FromBytes(data);

  public static DvVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DV video file not found.", file.FullName);

    return DvVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(DvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return DvVideoReader.ReadPackets(container, streamIndexFilter: null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(DvVideoContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if (streamIndex < 0 || streamIndex >= container._streams.Length)
      return [];
    return DvVideoReader.ReadPackets(container, streamIndexFilter: streamIndex);
  }

  public static VideoMetadata Metadata(DvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
