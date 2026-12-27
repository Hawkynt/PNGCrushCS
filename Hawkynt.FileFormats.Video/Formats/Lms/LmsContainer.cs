using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lms;

/// <summary>Headerless Ecco the Dolphin Sega CD video, in fixed audio/video groups.</summary>
[FormatMimeType("video/x-lms")]
public sealed class LmsContainer : IVideoContainerReader<LmsContainer> {

  internal const int PrefixSize = 2048;
  internal const int ChannelSize = 8820;
  internal const int PaddingSize = 1420;
  internal const int ChannelBlock = PrefixSize + ChannelSize + PaddingSize;
  internal const int AudioArea = 2 * ChannelBlock;
  internal const int FrameSize = 8192;
  internal const int FramesPerGroup = 12;
  internal const int GroupSize = AudioArea + FrameSize * FramesPerGroup;
  internal const int FramingSize = 2 * (PrefixSize + PaddingSize);

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("LMS ");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("LMSA");

  private readonly ReadOnlyMemory<byte> _data;

  private LmsContainer(ReadOnlyMemory<byte> data) {
    if (data.Length == 0)
      throw new InvalidDataException("An LMS file contains no groups.");
    this._data = data;
  }

  public static string PrimaryExtension => ".lms";
  public static string[] FileExtensions => [".lms"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;
  public static LmsContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static LmsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(LmsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "lms",
        Width = 128, Height = 128, BitsPerPixel = 4 },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "lms-planar-pcm",
        Channels = 2 },
    ];
  }

  public static VideoMetadata Metadata(LmsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(LmsContainer container) => _Walk(container, null);

  public static IEnumerable<CodedPacket> ReadPackets(LmsContainer container, int streamIndex)
    => streamIndex is 0 or 1 ? _Walk(container, streamIndex) : [];

  private static IEnumerable<CodedPacket> _Walk(LmsContainer container, int? streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    var remaining = container._data;
    long frame = 0;
    while (!remaining.IsEmpty) {
      var first = frame;
      for (var i = 0; i < FramesPerGroup; ++i) {
        if (remaining.Length < FrameSize)
          throw new InvalidDataException($"Truncated LMS frame {frame}.");
        if (streamIndex != 1)
          yield return new(0, remaining[..FrameSize], frame, frame, 1, true);
        remaining = remaining[FrameSize..];
        ++frame;
      }
      if (remaining.Length < AudioArea)
        throw new InvalidDataException("Truncated LMS group audio area.");
      if (streamIndex != 0)
        yield return _ReadAudio(remaining, first);
      remaining = remaining[AudioArea..];
    }
  }

  private static CodedPacket _ReadAudio(ReadOnlyMemory<byte> group, long frame) {
    var payload = new byte[2 * ChannelSize];
    var framing = new byte[FramingSize];
    var source = group.Span;
    for (var channel = 0; channel < 2; ++channel) {
      var block = source.Slice(channel * ChannelBlock, ChannelBlock);
      var privateOffset = channel * (PrefixSize + PaddingSize);
      block[..PrefixSize].CopyTo(framing.AsSpan(privateOffset));
      block.Slice(PrefixSize, ChannelSize).CopyTo(payload.AsSpan(channel * ChannelSize));
      block[(PrefixSize + ChannelSize)..].CopyTo(framing.AsSpan(privateOffset + PrefixSize));
    }

    return new(1, payload, frame, frame, FramesPerGroup, true, ContainerPrivateData: framing);
  }
}
