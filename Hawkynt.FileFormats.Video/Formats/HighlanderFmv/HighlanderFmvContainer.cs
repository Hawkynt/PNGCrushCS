using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.HighlanderFmv;

/// <summary>Demuxes the chunk-framed FMV clips of the Highlander PC prototype. Pictures remain coded.</summary>
/// <remarks>The published format description names no video frame rate or index. See SPEC.md for
/// the framing interpretation and limitations; no original clip has yet been verified.</remarks>
[FormatMimeType("video/x-highlander-fmv")]
public sealed class HighlanderFmvContainer : IVideoContainerReader<HighlanderFmvContainer> {
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("HLFM");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("AUD1");
  internal const int Width = 320;
  internal const int Height = 240;
  internal const int SampleRate = 22050;
  private const int _PREFIX_SIZE = 8;

  private readonly ReadOnlyMemory<byte> _data;

  private HighlanderFmvContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < _PREFIX_SIZE)
      throw new InvalidDataException("Truncated Highlander FMV header.");
    if (!data.Span[..4].SequenceEqual("FMV*"u8))
      throw new NotSupportedException("Highlander FMV requires the FMV* signature.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data.Span[4..]) != 0)
      throw new InvalidDataException("Highlander FMV requires an empty FMV* header.");
    this._data = data;
  }

  public static string PrimaryExtension => ".fmv";
  public static string[] FileExtensions => [".fmv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("FMV*"u8);

  public static HighlanderFmvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static HighlanderFmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static HighlanderFmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HighlanderFmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "hl-fmv",
      Width = Width, Height = Height, BitsPerPixel = 8,
    };

    // There is no stream table. Inspect complete chunk prefixes until audio is found or the
    // valid prefix ends. Packet enumeration itself reports any malformed suffix.
    var data = container._data.Span;
    for (var at = _PREFIX_SIZE; at <= data.Length - _PREFIX_SIZE;) {
      var tag = data.Slice(at, 4);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]);
      if (length > data.Length - at - _PREFIX_SIZE)
        break;
      if (tag.SequenceEqual("AUD1"u8))
        return [video, new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
          SampleRate = SampleRate, Channels = 1, BitsPerSample = 8, TimeBase = new(1, SampleRate),
        }];
      if (!tag.SequenceEqual("VID3"u8))
        break;
      at += _PREFIX_SIZE + (int)length;
    }

    return [video];
  }

  public static IEnumerable<CodedPacket> ReadPackets(HighlanderFmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    long frame = 0, sample = 0;
    for (var at = _PREFIX_SIZE; at < data.Length;) {
      if (data.Length - at < _PREFIX_SIZE)
        throw new InvalidDataException($"Truncated Highlander FMV chunk header at {at}.");

      var tag = data.Span.Slice(at, 4);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 4)..]);
      if (length > data.Length - at - _PREFIX_SIZE)
        throw new InvalidDataException($"Truncated Highlander FMV chunk payload at {at}: {length} bytes declared.");

      var payload = data.Slice(at + _PREFIX_SIZE, (int)length);
      at += _PREFIX_SIZE + (int)length;

      if (tag.SequenceEqual("END*"u8)) {
        if (length != 0 || at != data.Length)
          throw new InvalidDataException("Highlander FMV END* must be empty and terminate the file.");
        yield break;
      }

      if (tag.SequenceEqual("VID3"u8)) {
        if (length < 4)
          throw new InvalidDataException("Highlander FMV VID3 lacks its compression size.");
        yield return new(0, payload, frame, frame, 1, true);
        ++frame;
      } else if (tag.SequenceEqual("AUD1"u8)) {
        yield return new(1, payload, sample, sample, length, true);
        sample += length;
      } else
        throw new NotSupportedException($"Highlander FMV chunk '{Encoding.ASCII.GetString(tag)}' is unsupported.");
    }

    throw new InvalidDataException("Highlander FMV is missing its END* marker.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(HighlanderFmvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(HighlanderFmvContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }
}
