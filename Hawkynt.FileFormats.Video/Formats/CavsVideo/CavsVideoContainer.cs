using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CavsVideo;

/// <summary>A raw Chinese AVS1-P2 (GB/T 20090.2, Jizhun / Broadcasting profile) elementary video stream (<c>.cavs</c>).</summary>
/// <remarks>
/// Start-code framing and probe criteria cross-checked against GB/T 20090.2 and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/cavsvideodec.c</c>. Sequence headers begin with <c>00 00 01 B0</c> followed by profile
/// <c>0x20</c> (Jizhun) or <c>0x48</c> (Broadcasting); coded intra pictures open with <c>00 00 01 B3</c>
/// and inter pictures with <c>00 00 01 B6</c>.
/// </remarks>
[FormatDetectionPriority(97)]
[FormatMimeType("video/x-cavs")]
public sealed class CavsVideoContainer : IVideoContainerReader<CavsVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal CavsVideoContainer(ReadOnlyMemory<byte> data, CavsSequenceHeader header) {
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
        Codec = CodecTag.FromCharacters("cavs"),
        CodecId = "cavs",
        Width = header.Width,
        Height = header.Height,
        BitsPerPixel = 8,
        FrameRate = rate,
        TimeBase = tb,
        CodecPrivateData = header.RawHeader,
      },
    ];

    this._metadata = new() {
      TextEntries = [
        new("profile", header.ProfileId switch {
          0x20 => "Jizhun (0x20)",
          0x48 => "Broadcasting (0x48)",
          _ => $"0x{header.ProfileId:X2}",
        }),
        new("level", $"0x{header.LevelId:X2}"),
        new("progressive", header.Progressive ? "true" : "false"),
        new("chroma_format", header.ChromaFormat == 1 ? "4:2:0" : header.ChromaFormat.ToString()),
      ],
      Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters("cavs"))],
    };
  }

  /// <summary>The raw AVS1-P2 elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Parsed opening sequence header.</summary>
  internal CavsSequenceHeader Header { get; }

  public static string PrimaryExtension => ".cavs";
  public static string[] FileExtensions => [".cavs"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => CavsVideoReader.LooksLikeByteStream(header) ? true : null;

  public static CavsVideoContainer FromSpan(ReadOnlySpan<byte> data) => CavsVideoReader.FromSpan(data);
  public static CavsVideoContainer FromBytes(byte[] data) => CavsVideoReader.FromBytes(data);

  public static CavsVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CAVS elementary video file not found.", file.FullName);

    return CavsVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CavsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(CavsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return CavsVideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(CavsVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(CavsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
