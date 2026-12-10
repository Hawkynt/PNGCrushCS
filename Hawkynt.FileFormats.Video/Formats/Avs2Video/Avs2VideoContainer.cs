using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Avs2Video;

/// <summary>A raw AVS2-P2 (GB/T 33475.2 / IEEE 1857.4) elementary video stream (<c>.avs2</c>, <c>.avs</c>).</summary>
/// <remarks>
/// Sequence header layout, start codes, and probe criteria cross-checked against IEEE 1857.4 and
/// FFmpeg's LGPL-2.1-or-later <c>libavformat/avs2dec.c</c> and <c>libavcodec/avs2_parser.c</c>.
/// </remarks>
[FormatDetectionPriority(96)]
[FormatMimeType("video/x-avs2")]
public sealed class Avs2VideoContainer : IVideoContainerReader<Avs2VideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Avs2VideoContainer(ReadOnlyMemory<byte> data, Avs2SequenceHeader header) {
    this.Data = data;
    this.Header = header;

    var rate = header.FrameRate;
    var tb = rate.Numerator > 0 && rate.Denominator > 0
      ? new Rational(rate.Denominator, rate.Numerator)
      : default;

    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("avs2"),
        CodecId = "avs2",
        Width = header.Width,
        Height = header.Height,
        BitsPerPixel = header.BitDepth,
        FrameRate = rate,
        TimeBase = tb,
        CodecPrivateData = header.RawHeader,
      },
    ];

    this._metadata = new() {
      TextEntries = [
        new("profile", header.ProfileId switch {
          0x20 => "Main (0x20)",
          0x22 => "Main10 (0x22)",
          0x30 => "Main Picture (0x30)",
          0x32 => "Main10 Picture (0x32)",
          _ => $"0x{header.ProfileId:X2}",
        }),
        new("level", $"0x{header.LevelId:X2}"),
        new("progressive", header.Progressive ? "true" : "false"),
        new("chroma_format", header.ChromaFormat switch {
          1 => "4:2:0",
          2 => "4:2:2",
          _ => header.ChromaFormat.ToString(),
        }),
        new("sample_precision", header.SamplePrecisionBits.ToString()),
        new("encoding_precision", header.EncodingPrecisionBits.ToString()),
        new("10bit", header.Is10Bit ? "true" : "false"),
      ],
      Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters("avs2"))],
    };
  }

  /// <summary>The raw AVS2-P2 elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Parsed opening sequence header.</summary>
  internal Avs2SequenceHeader Header { get; }

  public static string PrimaryExtension => ".avs2";
  public static string[] FileExtensions => [".avs2", ".avs"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Avs2VideoReader.LooksLikeByteStream(header) ? true : null;

  public static Avs2VideoContainer FromSpan(ReadOnlySpan<byte> data) => Avs2VideoReader.FromSpan(data);
  public static Avs2VideoContainer FromBytes(byte[] data) => Avs2VideoReader.FromBytes(data);

  public static Avs2VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AVS2 elementary video file not found.", file.FullName);

    return Avs2VideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Avs2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Avs2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Avs2VideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Avs2VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Avs2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
