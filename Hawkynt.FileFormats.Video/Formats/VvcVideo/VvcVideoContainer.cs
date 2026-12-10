using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.VvcVideo;

/// <summary>A raw ITU-T H.266 / ISO/IEC 23090-3 (VVC) Annex B elementary byte stream.</summary>
/// <remarks>
/// Parses 2-byte VVC NAL unit headers (<c>nuh_layer_id</c>, <c>nal_unit_type</c>,
/// <c>nuh_temporal_id_plus1</c>), extracts resolution and bit depth from SPS RBSPs (removing
/// <c>00 00 03</c> emulation-prevention bytes), and splits the stream at access-unit boundaries
/// (AUD/OPI/DCI/VPS/SPS/PPS/APS/PH/SEI and VCL slice headers with embedded picture headers).
/// <para/>
/// Cross-checked against ITU-T H.266 (09/2023) clause 7.3–7.4 and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/vvcdec.c</c> and <c>libavcodec/vvc_parser.c</c>.
/// </remarks>
[FormatMimeType("video/H266", "video/vvc", "video/x-vvc")]
[FormatDetectionPriority(-1)]
public sealed class VvcVideoContainer : IVideoContainerReader<VvcVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal VvcVideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw VVC Annex B byte stream.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".vvc";
  public static string[] FileExtensions => [".vvc", ".266", ".h266"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => VvcVideoReader.LooksLikeByteStream(header) ? true : null;

  public static VvcVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => VvcVideoReader.FromSpan(data);

  public static VvcVideoContainer FromBytes(byte[] data)
    => VvcVideoReader.FromBytes(data);

  public static VvcVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("H.266/VVC video file not found.", file.FullName);

    return VvcVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(VvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(VvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return VvcVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(VvcVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(VvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
