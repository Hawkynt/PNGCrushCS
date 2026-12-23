using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Amv;

/// <summary>Reads the portable player AMV variant of RIFF.</summary>
[FormatMimeType("video/amv")]
public sealed class AmvContainer : IVideoContainerReader<AmvContainer> {
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("AMV ");
  internal static readonly CodecTag AudioTag = CodecTag.FromCharacters("AMVA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _packetStart;
  private readonly MediaStreamInfo[] _streams;
  private readonly TimeSpan _duration;

  private AmvContainer(ReadOnlyMemory<byte> data, int packetStart, MediaStreamInfo[] streams, TimeSpan duration) {
    this._data = data;
    this._packetStart = packetStart;
    this._streams = streams;
    this._duration = duration;
  }

  public static string PrimaryExtension => ".amv";
  public static string[] FileExtensions => [".amv"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("AMV "u8) ? true : null;

  public static AmvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static AmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static AmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(AmvContainer container) => container._streams;

  public static VideoMetadata Metadata(AmvContainer container)
    => new() { Duration = container._duration, Streams = [new(0, MediaStreamKind.Video, VideoTag), new(1, MediaStreamKind.Audio, AudioTag)] };

  public static IEnumerable<CodedPacket> ReadPackets(AmvContainer container) {
    var data = container._data;
    var at = container._packetStart;
    long videoTime = 0, audioTime = 0;
    while (at < data.Length) {
      // The reference muxer pads the entire movi, not each packet.
      if ((at & 1) != 0 && data.Span[at] == 0 && (at + 1 == data.Length ||
          data.Span[(at + 1)..].StartsWith("AMV_END_"u8)))
        ++at;
      if (at == data.Length || data.Span[at..].StartsWith("AMV_END_"u8))
        yield break;
      var (tag, size, body) = _Chunk(data.Span, at);
      var payload = data.Slice(body, size);
      switch (tag) {
        case "00dc":
          yield return new(0, payload, videoTime, videoTime, 1, true);
          ++videoTime;
          break;
        case "01wb":
          var samples = AudioSamples(payload.Span);
          yield return new(1, payload, audioTime, audioTime, samples, true);
          audioTime += samples;
          break;
        default:
          throw new NotSupportedException($"AMV packet chunk '{tag}' is not supported.");
      }

      at = body + size;
      if ((size & 1) != 0 && at < data.Length && data.Span[at] == 0 &&
          !_IsPacketTag(data.Span[at..]) && _IsPacketTag(data.Span[(at + 1)..]))
        ++at;
    }
  }

  private static bool _IsPacketTag(ReadOnlySpan<byte> data)
    => data.StartsWith("00dc"u8) || data.StartsWith("01wb"u8) || data.StartsWith("AMV_END_"u8);

  public static IEnumerable<CodedPacket> ReadPackets(AmvContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  internal static uint AudioSamples(ReadOnlySpan<byte> payload) {
    if (payload.Length < 8)
      throw new InvalidDataException("AMV IMA ADPCM packet has no complete block header.");
    var count = _U32(payload, 4);
    // The step index is one byte; some writers store garbage in the reserved byte after it
    // (FFmpeg libavcodec/adpcm.c reads only the low byte for the same reason).
    if (payload[2] > 88 || count == 0 ||
        count > (payload.Length - 8L) * 2)
      throw new InvalidDataException("AMV IMA ADPCM packet has an invalid step index or sample count.");
    return count;
  }

  private static uint _U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

  private static (string Tag, int Size, int Body) _Chunk(ReadOnlySpan<byte> data, int at) {
    if (at > data.Length - 8)
      throw new InvalidDataException("Truncated AMV chunk header.");
    var size = _U32(data, at + 4);
    var body = at + 8;
    var tag = Encoding.ASCII.GetString(data.Slice(at, 4));
    if (tag != "LIST" && size > data.Length - body)
      throw new InvalidDataException($"AMV chunk '{tag}' extends beyond the file.");
    return (tag, tag == "LIST" ? 0 : (int)size, body);
  }

  private static AmvContainer _Open(ReadOnlyMemory<byte> memory) {
    var data = memory.Span;
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Missing RIFF AMV signature.");

    uint width = 0, height = 0, rate = 0, scale = 0, microseconds = 0, sampleRate = 0;
    ushort channels = 0, bits = 0;
    var streamCount = 0;
    var duration = TimeSpan.Zero;
    var at = 12;
    while (at < data.Length) {
      var (tag, size, body) = _Chunk(data, at);
      if (tag == "LIST") {
        if (body > data.Length - 4)
          throw new InvalidDataException("Truncated AMV list type.");
        var type = Encoding.ASCII.GetString(data.Slice(body, 4));
        if (type == "movi") {
          if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || streamCount != 2 ||
              sampleRate is 0 or > int.MaxValue || channels != 1 || bits != 16)
            throw new InvalidDataException("AMV requires valid video dimensions and mono 16-bit audio metadata.");
          if (rate == 0 || scale == 0) {
            rate = 1000000;
            scale = microseconds;
          }
          if (scale == 0)
            throw new InvalidDataException("AMV has no valid frame timing.");
          return new(memory, body + 4, [
            new() { Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag, CodecId = "amv",
              Width = (int)width, Height = (int)height, TimeBase = new(scale, rate), FrameRate = new(rate, scale) },
            new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "adpcm_ima_amv",
              SampleRate = (int)sampleRate, Channels = channels, BitsPerSample = bits, TimeBase = new(1, sampleRate) },
          ], duration);
        }

        if (type == "strl")
          ++streamCount;
        else if (type != "hdrl")
          throw new NotSupportedException($"AMV header list '{type}' is not supported.");
        at = body + 4;
        continue;
      }

      var chunk = data.Slice(body, size);
      if (tag == "amvh") {
        if (size < 56)
          throw new InvalidDataException("Truncated AMV main header.");
        microseconds = _U32(chunk, 0);
        width = _U32(chunk, 32);
        height = _U32(chunk, 36);
        rate = _U32(chunk, 40);
        scale = _U32(chunk, 44);
        duration = TimeSpan.FromSeconds(chunk[52] + 60L * chunk[53] + 3600L * BinaryPrimitives.ReadUInt16LittleEndian(chunk[54..]));
      } else if (tag == "strf" && streamCount == 2) {
        if (size < 16)
          throw new InvalidDataException("Truncated AMV audio format.");
        channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
        sampleRate = _U32(chunk, 4);
        bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
      } else if (tag is not ("strh" or "strf" or "JUNK"))
        throw new NotSupportedException($"AMV header chunk '{tag}' is not supported.");

      at = body + size;
      if ((size & 1) != 0 && at < data.Length)
        ++at;
    }
    throw new InvalidDataException("Missing AMV movi list.");
  }
}
