using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Amf;

/// <summary>Manic Karts AMF palette, picture and PCM records.</summary>
[FormatMimeType("video/x-manic-karts-amf")]
[FormatDetectionPriority(60)]
public sealed class AmfContainer : IVideoContainerReader<AmfContainer> {

  internal const byte Audio = 0x3d, Palette = 0x3e, Picture = 0x3f;
  internal const int SampleRate = 11025, FrameRate = 10;
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("AMF ");
  internal static readonly CodecTag AudioTag = new(1);
  internal static readonly CodecTag DataTag = CodecTag.FromCharacters("AMFD");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _frames, _width, _height, _end;
  private readonly bool _hasAudio, _hasData;

  private AmfContainer(ReadOnlyMemory<byte> data) {
    if (!MatchesSignature(data.Span).GetValueOrDefault())
      throw new InvalidDataException("Invalid Manic Karts AMF header or initial palette.");
    this._data = data;
    this._frames = _U16(data.Span);
    this._width = _U16(data.Span[2..]);
    this._height = _U16(data.Span[4..]);
    var frames = 0;
    var at = 8;
    this._end = data.Length;
    while (at < data.Length) {
      if (frames == this._frames && data.Span[at..].StartsWith("BM"u8)) {
        this._end = at;
        break;
      }
      if (!TryRecord(data.Span[at..], out var size))
        break;
      switch (data.Span[at]) {
        case Picture: ++frames; break;
        case Palette: break;
        case Audio: this._hasAudio = true; break;
        default: this._hasData = true; break;
      }
      at += size;
    }
  }

  public static string PrimaryExtension => ".amf";
  public static string[] FileExtensions => [".amf"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 12 || _U16(header) == 0
        || _U16(header[2..]) is < 1 or > 4096 || _U16(header[4..]) is < 1 or > 4096
        || _U16(header[6..]) != 2 || header[8] != Palette
        || !TryRecord(header[8..], out var size))
      return false;
    return IsPalette(header.Slice(11, size - 3));
  }

  internal static bool IsPalette(ReadOnlySpan<byte> payload) {
    if (payload.IsEmpty || payload.Length != 1 + (256 - payload[0]) * 3)
      return false;
    foreach (var component in payload[1..])
      if (component > 63)
        return false;
    return true;
  }

  internal static bool TryRecord(ReadOnlySpan<byte> data, out int size) {
    size = data.Length >= 3 ? 3 + _U16(data[1..]) : 0;
    return size != 0 && size <= data.Length;
  }

  private static int _U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);

  public static AmfContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static AmfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }
  public static AmfContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  public static IReadOnlyList<MediaStreamInfo> Streams(AmfContainer container) {
    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag, CodecId = "amf",
        Width = container._width, Height = container._height, BitsPerPixel = 8,
        TimeBase = new(1, FrameRate), FrameRate = new(FrameRate, 1),
        DeclaredFrameCount = container._frames, ContainerPrivateData = container._data[container._end..],
      },
    };
    if (container._hasAudio)
      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "pcm_u8",
        SampleRate = SampleRate, Channels = 1, BitsPerSample = 8, TimeBase = new(1, SampleRate),
      });
    if (container._hasData)
      streams.Add(new() { Index = streams.Count, Kind = MediaStreamKind.Data, Codec = DataTag });
    return streams;
  }

  public static VideoMetadata Metadata(AmfContainer container) => new() {
    Duration = TimeSpan.FromSeconds((double)container._frames / FrameRate),
    Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(AmfContainer container) {
    var data = container._data[..container._end];
    long frame = 0, sample = 0;
    for (var at = 8; at < data.Length;) {
      if (!TryRecord(data.Span[at..], out var size))
        throw new InvalidDataException($"Truncated AMF record at {at}.");
      var record = data.Slice(at, size);
      at += size;
      switch (record.Span[0]) {
        case Palette:
          if (!IsPalette(record.Span[3..]))
            throw new InvalidDataException("Invalid AMF palette.");
          yield return new(0, record);
          break;
        case Picture:
          if (frame >= container._frames)
            throw new InvalidDataException("AMF has more pictures than declared.");
          yield return new(0, record, frame, frame, 1);
          ++frame;
          break;
        case Audio:
          if (size < 9)
            throw new InvalidDataException("Truncated AMF PCM header.");
          var samples = size - 9;
          yield return new(1, record[9..], sample, sample, samples, true, ContainerPrivateData: record.Slice(3, 6));
          sample += samples;
          break;
        default:
          yield return new(container._hasAudio ? 2 : 1, record);
          break;
      }
    }
    if (frame != container._frames)
      throw new InvalidDataException($"Truncated AMF: {frame} of {container._frames} pictures.");
  }
}
