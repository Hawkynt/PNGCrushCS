using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Bmv;

/// <summary>Headerless Discworld II BMV packet stream (not Discworld III BMVi).</summary>
[FormatMimeType("video/x-bmv")]
public sealed class BmvContainer : IVideoContainerReader<BmvContainer> {

  internal const int AudioFlag = 0x20;
  internal const int MaxPayload = 0xFFFFFF;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("BMVV");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("BMVA");

  private readonly ReadOnlyMemory<byte> _data;
  private BmvContainer(ReadOnlyMemory<byte> data) => this._data = data;

  public static string PrimaryExtension => ".bmv";
  public static string[] FileExtensions => [".bmv"];

  // There is no magic: arbitrary bytes must not be identified as BMV.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static BmvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static BmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static BmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(BmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "bmv_video",
        Width = 640, Height = 429, BitsPerPixel = 8,
        TimeBase = new Rational(1, 12), FrameRate = new Rational(12, 1),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "bmv_audio",
        SampleRate = 22050, Channels = 2, TimeBase = new Rational(1, 22050),
      },
    ];
  }

  public static VideoMetadata Metadata(BmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(BmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = 0;
    long frame = 0, sample = 0;
    while (at < data.Length) {
      var type = data.Span[at++];
      if (type == 0)
        continue;
      if (type == 1)
        yield break;
      if ((type & 3) is not (2 or 3))
        throw new InvalidDataException($"Unsupported BMV record type 0x{type:X2}.");
      if (data.Length - at < 3)
        throw new InvalidDataException("Truncated BMV record length.");
      var size = data.Span[at] | (data.Span[at + 1] << 8) | (data.Span[at + 2] << 16);
      at += 3;
      if (size == 0 || size > data.Length - at)
        throw new InvalidDataException("Empty or truncated BMV record payload.");
      var payload = data.Slice(at, size);
      var audioLength = AudioLength(type, payload.Span);
      if (audioLength != 0) {
        var duration = payload.Span[0] * 32;
        yield return new(1, payload[..audioLength], sample, sample, duration, IsKeyFrame: true);
        sample += duration;
      }

      // FFmpeg's video codec consumes the type and the complete original payload.
      var video = new byte[size + 1];
      video[0] = type;
      payload.Span.CopyTo(video.AsSpan(1));
      // An intra picture with its own palette and the implicit -640 offset needs no earlier picture.
      yield return new(0, video, frame, frame, 1, IsKeyFrame: (type & 0x0F) == 0x0B);
      ++frame;
      at += size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(BmvContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  internal static int AudioLength(byte type, ReadOnlySpan<byte> payload) {
    if ((type & AudioFlag) == 0)
      return 0;
    if (payload.IsEmpty)
      throw new InvalidDataException("Missing BMV audio block count.");
    var length = 1 + payload[0] * 65;
    if (length >= payload.Length)
      throw new InvalidDataException("Truncated BMV counted audio prefix or missing video payload.");
    return length;
  }
}
