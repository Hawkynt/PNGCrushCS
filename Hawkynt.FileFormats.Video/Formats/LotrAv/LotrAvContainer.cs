using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LotrAv;

/// <summary>Interplay's signatureless Lord of the Rings CD-ROM cutscene format.</summary>
/// <remarks>See FORMAT.md for the documented packet layout and reference provenance.</remarks>
[FormatMimeType("video/x-lotr-av")]
public sealed class LotrAvContainer : IVideoContainerReader<LotrAvContainer> {

  internal const int Width = 224, Height = 144, PaletteSize = 768, AudioSize = 732, InitialAudio = 14;
  internal const int SampleRate = 11025, TileCount = 504, TableSize = TileCount * 2;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("LOTR");
  internal static readonly CodecTag AudioCodec = new(1);
  internal static readonly Rational VideoTimeBase = new(AudioSize, SampleRate);
  internal static readonly Rational AudioTimeBase = new(1, SampleRate);

  private readonly ReadOnlyMemory<byte> _data;

  private LotrAvContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < PaletteSize + InitialAudio * AudioSize + TableSize)
      throw new InvalidDataException("Lord of the Rings AV lacks its palette, initial audio or first picture table.");
    this._data = data;
  }

  public static string PrimaryExtension => ".av";
  public static string[] FileExtensions => [".av"];

  /// <summary>No magic bytes exist; the registry must use the extension or an explicit format.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static LotrAvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static LotrAvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(LotrAvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "lotr-av",
        Width = Width, Height = Height, BitsPerPixel = 8, TimeBase = VideoTimeBase,
        FrameRate = new(SampleRate, AudioSize), CodecPrivateData = container._data[..PaletteSize],
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
        SampleRate = SampleRate, Channels = 1, BitsPerSample = 8, TimeBase = AudioTimeBase,
      },
    ];
  }

  public static VideoMetadata Metadata(LotrAvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(LotrAvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = PaletteSize;
    long samples = 0, frame = 0;
    for (var i = 0; i < InitialAudio; ++i) {
      yield return new(1, data.Slice(at, AudioSize), samples, samples, AudioSize, true);
      at += AudioSize;
      samples += AudioSize;
    }

    while (at < data.Length) {
      var (length, key) = PictureSize(data.Span[at..]);
      // A later raw picture refreshes only one of the two alternating buffers.
      // Starting there could lose pixels referenced by the following picture.
      yield return new(0, data.Slice(at, length), frame, frame, 1, key && frame == 0);
      at += length;
      ++frame;
      if (at == data.Length)
        yield break;
      if (data.Length - at < AudioSize)
        throw new InvalidDataException("Lord of the Rings AV has a truncated audio block.");
      yield return new(1, data.Slice(at, AudioSize), samples, samples, AudioSize, true);
      at += AudioSize;
      samples += AudioSize;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(LotrAvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  internal static (int Length, bool Key) PictureSize(ReadOnlySpan<byte> data) {
    if (data.Length < TableSize)
      throw new InvalidDataException("Lord of the Rings AV has a truncated picture descriptor table.");
    var raw = 0;
    for (var i = 0; i < TableSize; i += 2)
      if (data[i] == 255 && data[i + 1] == 255)
        ++raw;
    var size = TableSize + raw * 64;
    if (data.Length < size)
      throw new InvalidDataException("Lord of the Rings AV has a truncated raw tile body.");
    return (size, raw == TileCount);
  }
}
