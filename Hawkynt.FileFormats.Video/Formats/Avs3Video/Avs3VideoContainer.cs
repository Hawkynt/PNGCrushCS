using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Avs3Video;

/// <summary>A raw AVS3-P2 (IEEE 1857.10) elementary video stream (<c>.avs3</c>).</summary>
/// <remarks>
/// Sequence header layout, marker bits, and picture splitting cross-checked against IEEE 1857.10 and
/// FFmpeg's LGPL-2.1-or-later <c>libavformat/avs3dec.c</c> and <c>libavcodec/avs3_parser.c</c>.
/// </remarks>
[FormatDetectionPriority(95)]
[FormatMimeType("video/x-avs3")]
public sealed class Avs3VideoContainer : IVideoContainerReader<Avs3VideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Avs3VideoContainer(ReadOnlyMemory<byte> data, Avs3SequenceHeader header, bool hasHdrMetadata) {
    this.Data = data;
    this.Header = header;
    this.HasHdrMetadata = hasHdrMetadata;

    var rate = header.FrameRate;
    var tb = rate.Numerator > 0 && rate.Denominator > 0
      ? new Rational(rate.Denominator, rate.Numerator)
      : default;

    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("avs3"),
        CodecId = "avs3",
        Width = header.Width,
        Height = header.Height,
        BitsPerPixel = header.BitDepth,
        FrameRate = rate,
        TimeBase = tb,
        CodecPrivateData = header.RawHeader,
      },
    ];

    var entries = new List<TextMetadataEntry> {
      new("profile", header.ProfileId switch {
        0x20 => "Main (0x20)",
        0x22 => "Main10 (0x22)",
        0x30 => "High (0x30)",
        0x32 => "High10 (0x32)",
        _ => $"0x{header.ProfileId:X2}",
      }),
      new("level", $"0x{header.LevelId:X2}"),
      new("progressive", header.Progressive ? "true" : "false"),
      new("library_stream", header.LibraryStream ? "true" : "false"),
      new("library_picture_enabled", header.LibraryPictureEnabled ? "true" : "false"),
      new("chroma_format", header.ChromaFormat switch {
        1 => "4:2:0",
        2 => "4:2:2",
        _ => header.ChromaFormat.ToString(),
      }),
      new("bit_depth", header.BitDepth.ToString()),
    };

    if (hasHdrMetadata)
      entries.Add(new("hdr_metadata", "true"));

    this._metadata = new() {
      TextEntries = entries,
      Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters("avs3"))],
    };
  }

  /// <summary>The raw AVS3-P2 elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Parsed opening sequence header.</summary>
  internal Avs3SequenceHeader Header { get; }

  /// <summary>Whether an AVS3 HDR mastering display / content light level extension (<c>00 00 01 B5</c>, id <c>0x0A</c>) was observed.</summary>
  public bool HasHdrMetadata { get; }

  public static string PrimaryExtension => ".avs3";
  public static string[] FileExtensions => [".avs3"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Avs3VideoReader.LooksLikeByteStream(header) ? true : null;

  public static Avs3VideoContainer FromSpan(ReadOnlySpan<byte> data) => Avs3VideoReader.FromSpan(data);
  public static Avs3VideoContainer FromBytes(byte[] data) => Avs3VideoReader.FromBytes(data);

  public static Avs3VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AVS3 elementary video file not found.", file.FullName);

    return Avs3VideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Avs3VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Avs3VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Avs3VideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Avs3VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Avs3VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
