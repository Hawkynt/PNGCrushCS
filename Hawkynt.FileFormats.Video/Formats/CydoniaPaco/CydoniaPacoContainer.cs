using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CydoniaPaco;

/// <summary>Cydonia Paco chunk container, distinct from PACo. Keeps all coded and control records opaque.</summary>
/// <remarks>See cydonia-paco-format.md for the independently derived layout and its limitations.</remarks>
[FormatMimeType("video/x-cydonia-paco")]
public sealed class CydoniaPacoContainer : IVideoContainerReader<CydoniaPacoContainer> {

  private const int _HEADER_SIZE = 16;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _controlIndex;
  private readonly bool _hasAudio;

  private CydoniaPacoContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Cydonia Paco initialization header is missing or truncated.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[9..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[11..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException("Cydonia Paco dimensions must be positive.");

    this._data = data;
    this._hasAudio = data.Span[15] != 0;

    // Inspect chunk headers only, without collecting packets or reading a damaged tail.
    var hasControl = false;
    var sawFrame = false;
    var paletted = false;
    int? firstAudioSize = null;
    for (var at = _HEADER_SIZE; _TryChunk(data, at, out var type, out var size); at += 5 + size) {
      if (type is 2 or 3)
        sawFrame = true;
      else if (type == 5 && this._hasAudio)
        firstAudioSize ??= size;
      else if (type != 20 || !this._hasAudio) {
        hasControl = true;
        if (type == 4 && !sawFrame)
          paletted = true;
      }
    }

    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0, Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("CYDO"), CodecId = "cydonia",
        Width = width, Height = height, BitsPerPixel = paletted ? 8 : sawFrame ? 16 : 0,
        DeclaredFrameCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[13..]),
        ContainerPrivateData = data.Slice(15, 1),
      },
    };
    if (this._hasAudio) {
      var (rate, channels) = firstAudioSize switch {
        22050 => (11025, 1),
        44100 => (22050, 1),
        88200 => (22050, 2),
        _ => (0, 0),
      };
      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters("CYDA"), CodecId = "cydonia-audio",
        SampleRate = rate, Channels = channels, BitsPerSample = rate == 0 ? 0 : 16,
        TimeBase = rate == 0 ? Rational.Unknown : new Rational(1, rate),
      });
    }
    this._controlIndex = hasControl ? streams.Count : -1;
    if (hasControl)
      streams.Add(new() {
        Index = this._controlIndex, Kind = MediaStreamKind.Data,
        Codec = CodecTag.FromCharacters("CYDC"), CodecId = "cydonia-control",
      });
    this._streams = streams.ToArray();
  }

  public static string PrimaryExtension => ".pac";
  public static string[] FileExtensions => [".pac"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 9 && header[..4].SequenceEqual("Paco"u8)
      && header[4] == 1 && BinaryPrimitives.ReadUInt32LittleEndian(header[5..]) == 7 ? true : null;

  public static CydoniaPacoContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static CydoniaPacoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static CydoniaPacoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CydoniaPacoContainer container) => container._streams;

  public static VideoMetadata Metadata(CydoniaPacoContainer container) {
    var streams = container._streams;
    var metadata = new MediaStreamMetadata[streams.Length];
    for (var i = 0; i < streams.Length; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }

  public static IEnumerable<CodedPacket> ReadPackets(CydoniaPacoContainer container) {
    var data = container._data;
    long frame = 0;
    for (var at = _HEADER_SIZE; at < data.Length;) {
      if (!_TryChunk(data, at, out var type, out var size))
        throw new InvalidDataException($"Cydonia Paco chunk at byte {at} is truncated.");
      if (type == 1)
        throw new InvalidDataException($"Unexpected Cydonia Paco initialization chunk at byte {at}.");
      if (type == 20 && size != 4)
        throw new InvalidDataException($"Cydonia Paco silence chunk at byte {at} must contain a four-byte count.");

      var stream = type is 2 or 3 ? 0 : container._hasAudio && type is 5 or 20 ? 1 : container._controlIndex;
      long? timestamp = stream == 0 ? frame++ : null;
      yield return new(stream, data.Slice(at + 5, size), timestamp, timestamp,
        ContainerPrivateData: data.Slice(at, 1));
      at += 5 + size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(CydoniaPacoContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  private static bool _TryChunk(ReadOnlyMemory<byte> data, int at, out byte type, out int size) {
    type = 0;
    size = 0;
    if (at > data.Length - 5)
      return false;
    type = data.Span[at];
    var length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 1)..]);
    if (length > (uint)(data.Length - at - 5))
      return false;
    size = (int)length;
    return true;
  }
}
