using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.EvcVideo;

/// <summary>A raw MPEG-5 EVC (ISO/IEC 23094-1) Annex B length-prefixed NAL unit elementary stream (<c>.evc</c>).</summary>
/// <remarks>
/// Four-byte big-endian NAL unit length framing, 2-byte NAL unit header, SPS parsing, and access-unit
/// merging cross-checked against ISO/IEC 23094-1 and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/evcdec.c</c>, <c>libavcodec/evc.h</c>, and <c>libavcodec/evc_ps.c</c>.
/// </remarks>
[FormatDetectionPriority(98)]
[FormatMimeType("video/evc", "video/x-evc")]
public sealed class EvcVideoContainer : IVideoContainerReader<EvcVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal EvcVideoContainer(ReadOnlyMemory<byte> data, EvcSequenceParameterSet sps) {
    this.Data = data;
    this.Sps = sps;

    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("evc1"),
        CodecId = "evc",
        Width = sps.Width,
        Height = sps.Height,
        BitsPerPixel = sps.BitDepthLuma,
        CodecPrivateData = sps.RawSpsNal,
      },
    ];

    this._metadata = new() {
      TextEntries = [
        new("profile", sps.ProfileIdc switch {
          0 => "Baseline",
          1 => "Main",
          _ => sps.ProfileIdc.ToString(),
        }),
        new("level", sps.LevelIdc.ToString()),
        new("chroma_format", sps.ChromaFormatIdc switch {
          0 => "monochrome",
          1 => "4:2:0",
          2 => "4:2:2",
          3 => "4:4:4",
          _ => sps.ChromaFormatIdc.ToString(),
        }),
        new("bit_depth", sps.BitDepthLuma.ToString()),
      ],
      Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters("evc1"))],
    };
  }

  /// <summary>The raw MPEG-5 EVC Annex B bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Parsed opening Sequence Parameter Set.</summary>
  internal EvcSequenceParameterSet Sps { get; }

  public static string PrimaryExtension => ".evc";
  public static string[] FileExtensions => [".evc"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => EvcVideoReader.LooksLikeByteStream(header) ? true : null;

  public static EvcVideoContainer FromSpan(ReadOnlySpan<byte> data) => EvcVideoReader.FromSpan(data);
  public static EvcVideoContainer FromBytes(byte[] data) => EvcVideoReader.FromBytes(data);

  public static EvcVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MPEG-5 EVC video file not found.", file.FullName);

    return EvcVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(EvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return EvcVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(EvcVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(EvcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
