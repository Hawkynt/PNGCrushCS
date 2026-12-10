using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DiracVideo;

/// <summary>A raw BBC Dirac / SMPTE ST 2042 (VC-2) elementary stream container of <c>BBCD</c> parse units.</summary>
/// <remarks>
/// Walks the 13-byte parse-info chain (<c>"BBCD"</c>, parse code, next/previous parse offsets),
/// validates offset continuity across every parse unit, parses the interleaved Exp-Golomb sequence
/// header for picture dimensions and frame rate, and splits the stream into coded access units.
/// <para/>
/// Cross-checked against SMPTE ST 2042-1 (VC-2), the Dirac Bytestream Specification clause 10–11
/// and FFmpeg's LGPL-2.1-or-later <c>libavformat/diracdec.c</c>.
/// </remarks>
[FormatMimeType("video/x-dirac", "video/vc2")]
public sealed class DiracVideoContainer : IVideoContainerReader<DiracVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal DiracVideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw Dirac / VC-2 elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".drc";
  public static string[] FileExtensions => [".drc", ".vc2"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => DiracVideoReader.LooksLikeDiracStream(header) ? true : null;

  public static DiracVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => DiracVideoReader.FromSpan(data);

  public static DiracVideoContainer FromBytes(byte[] data)
    => DiracVideoReader.FromBytes(data);

  public static DiracVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Dirac/VC-2 video file not found.", file.FullName);

    return DiracVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DiracVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(DiracVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return DiracVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(DiracVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(DiracVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
