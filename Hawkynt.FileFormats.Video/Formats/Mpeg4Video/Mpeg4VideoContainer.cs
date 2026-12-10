using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mpeg4Video;

/// <summary>A raw MPEG-4 Part 2 Visual (ISO/IEC 14496-2) elementary stream, split at VOP boundaries.</summary>
/// <remarks>
/// Handles Visual Object Sequence (<c>00 00 01 B0</c>), Visual Object (<c>00 00 01 B5</c>), Video
/// Object (<c>00 00 01 00..1F</c>), Video Object Layer (<c>00 00 01 20..2F</c>), Group of VOPs
/// (<c>00 00 01 B3</c>), User Data (<c>00 00 01 B2</c>, including DivX/XviD packed-bitstream
/// markers) and Video Object Plane (<c>00 00 01 B6</c>) start codes.
/// <para/>
/// Detection relies strictly on MPEG-4 Visual start codes so Apple MP4 <c>.m4v</c> containers and
/// image formats sharing <c>.cmp</c> are never misidentified. Cross-checked against ISO/IEC 14496-2
/// clause 6.2 and FFmpeg's LGPL-2.1-or-later <c>libavformat/m4vdec.c</c> and
/// <c>libavcodec/mpeg4video_parser.c</c>.
/// </remarks>
[FormatMimeType("video/MP4V-ES", "video/mp4v-es", "video/x-m4v")]
[FormatDetectionPriority(-1)]
public sealed class Mpeg4VideoContainer : IVideoContainerReader<Mpeg4VideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Mpeg4VideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata, bool isPackedBitstream) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
    this.IsPackedBitstream = isPackedBitstream;
  }

  /// <summary>The raw MPEG-4 Visual elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Whether DivX/XviD packed-bitstream user data was detected in the stream.</summary>
  public bool IsPackedBitstream { get; }

  public static string PrimaryExtension => ".m4v";
  public static string[] FileExtensions => [".m4v", ".cmp", ".xvid", ".mpg4"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Mpeg4VideoReader.LooksLikeByteStream(header) ? true : null;

  public static Mpeg4VideoContainer FromSpan(ReadOnlySpan<byte> data)
    => Mpeg4VideoReader.FromSpan(data);

  public static Mpeg4VideoContainer FromBytes(byte[] data)
    => Mpeg4VideoReader.FromBytes(data);

  public static Mpeg4VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MPEG-4 video file not found.", file.FullName);

    return Mpeg4VideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Mpeg4VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Mpeg4VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Mpeg4VideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Mpeg4VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Mpeg4VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
