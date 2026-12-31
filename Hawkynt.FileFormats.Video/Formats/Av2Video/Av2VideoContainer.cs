using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Av2Video;

/// <summary>A bare AV2 stream: open bitstream units, each with its length before it.</summary>
/// <remarks>
/// A packet is one temporal unit, its delimiter included. AV1 files share the extension; their units start differently,
/// so the content tells which of the two a file is.
/// </remarks>
[FormatMimeType("video/AV2", "video/av2", "video/x-av2")]
[FormatDetectionPriority(-1)]
public sealed class Av2VideoContainer : IVideoContainerReader<Av2VideoContainer> {

  private static readonly MediaStreamInfo[] _STREAM = [
    new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("av02"),
    },
  ];

  public required ReadOnlyMemory<byte> Data { get; init; }

  public static string PrimaryExtension => ".av2";
  public static string[] FileExtensions => [".av2", ".obu"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => Av2VideoReader.LooksLikeStream(header) ? true : null;

  public static Av2VideoContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static Av2VideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!Av2VideoReader.LooksLikeStream(data))
      throw new InvalidDataException("The data does not start with an AV2 temporal delimiter.");

    return new() { Data = data };
  }

  public static Av2VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AV2 video file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Av2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _STREAM;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Av2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Av2VideoReader.Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Av2VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Av2VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _STREAM[0].Codec)] };
  }
}
