using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Ksv;

/// <summary>Read-only KSV1 game movie with MPEG-4 Part 2 pictures and optional continuous Cryo APC sound.</summary>
[FormatMimeType("video/x-ksv")]
[FormatMagicBytes([(byte)'K', (byte)'S', (byte)'V', (byte)'1'])]
public sealed class KsvContainer : IVideoContainerReader<KsvContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  private KsvContainer(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams, VideoMetadata metadata) {
    this.Data = data;
    this._streams = streams;
    this._metadata = metadata;
  }

  /// <summary>The original file, including its container headers and alignment.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".ksv";
  public static string[] FileExtensions => [".ksv"];

  public static KsvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static KsvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static KsvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(KsvContainer container) => container._streams;

  public static VideoMetadata Metadata(KsvContainer container) => container._metadata;

  private static KsvContainer _Open(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < 64 || !header[..4].SequenceEqual("KSV1"u8))
      throw new InvalidDataException("Missing or truncated KSV1 header.");

    var mode = _U16(header, 4);
    var descriptor = header[6];
    var width = _U16(header, 8);
    var height = _U16(header, 10);
    var timing = _U16(header, 24);
    var revision = _U32(header, 20);
    if (mode is not (0 or 256) || descriptor is not (0 or 0xb0) || header[7] != 16
        || _U16(header, 26) != 2 || (revision != 0 && !header.Slice(20, 4).SequenceEqual("V200"u8)))
      throw new NotSupportedException("Unsupported KSV1 header profile (size mode, audio descriptor, depth, revision or legacy field).");

    if (width == 0 || height == 0 || timing == 0 || _U32(header, 28) != (long)width * height * 2)
      throw new InvalidDataException("Invalid KSV1 display geometry or frame timing.");

    long externalPadding = 0, pictures = 0, audioCapacity = 0;
    MediaStreamInfo? audio = null;
    foreach (var chunk in _Chunks(data)) {
      externalPadding += chunk.ExternalPadding;
      var payload = data.Slice(chunk.Offset, chunk.Length);
      if (chunk.Video) {
        var key = _KeyFrame(payload.Span);
        if (pictures == 0 && !key)
          throw new InvalidDataException("The first KSV1 picture is not intra-coded.");
        ++pictures;
      } else {
        if (descriptor == 0)
          throw new InvalidDataException("KSV1 declares silence but contains an AA chunk.");
        if (audio == null) {
          audio = _AudioStream(payload);
          payload = payload[32..];
        }
        audioCapacity += (long)payload.Length * 2 / audio.Channels;
      }
    }

    if (pictures == 0 || pictures != _U32(header, 16))
      throw new InvalidDataException("KSV1 video count does not match the header.");
    if (_U32(header, 12) != data.Length - (mode == 0 ? externalPadding : 0))
      throw new InvalidDataException("KSV1 file size does not match its size-accounting mode.");
    if ((descriptor != 0 && audio == null) || (audio != null && audioCapacity < audio.DeclaredFrameCount.GetValueOrDefault()))
      throw new InvalidDataException("KSV1 APC audio is missing or shorter than its declared sample count.");

    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = width,
      Height = height,
      BitsPerPixel = 16,
      TimeBase = new Rational(timing, 200),
      FrameRate = new Rational(200, timing),
      DeclaredFrameCount = pictures,
    };

    MediaStreamInfo[] streams = audio == null ? [video] : [video, audio];
    var metadata = new VideoMetadata {
      EncodedBy = Encoding.ASCII.GetString(header.Slice(32, 32)).TrimEnd(' ', '\0'),
    };
    return new(data, streams, metadata);
  }

  private static MediaStreamInfo _AudioStream(ReadOnlyMemory<byte> payload) {
    var header = payload.Span;
    if (header.Length < 32)
      throw new InvalidDataException("Truncated KSV1 APC header.");
    if (!header[..12].SequenceEqual("CRYO_APC1.20"u8))
      throw new NotSupportedException("Unsupported KSV1 AA codec; expected Cryo APC 1.20.");
    var rate = _U32(header, 16);
    var stereo = _U32(header, 28);
    if (rate == 0 || rate > int.MaxValue || stereo > 1)
      throw new InvalidDataException("Invalid KSV1 APC sample rate or stereo flag.");

    return new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      CodecId = "adpcm_ima_apc",
      SampleRate = (int)rate,
      Channels = (int)stereo + 1,
      BitsPerSample = 4,
      TimeBase = new Rational(1, (int)rate),
      DeclaredFrameCount = _U32(header, 12),
      CodecPrivateData = payload[..32],
    };
  }

  /// <summary>Walks packet windows in file order; APC preload starts at sample zero.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(KsvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    long picture = 0, sample = 0;
    var firstAudio = true;
    var audio = container._streams.Length == 2 ? container._streams[1] : null;
    foreach (var chunk in _Chunks(container.Data)) {
      var payload = container.Data.Slice(chunk.Offset, chunk.Length);
      if (chunk.Video) {
        yield return new(0, payload, picture, picture, 1, _KeyFrame(payload.Span));
        ++picture;
        continue;
      }

      if (firstAudio) {
        payload = payload[32..];
        firstAudio = false;
      }
      var channels = audio!.Channels;
      var count = Math.Min((long)payload.Length * 2 / channels, audio.DeclaredFrameCount.GetValueOrDefault() - sample);
      if (count <= 0)
        continue;
      var bytes = (int)((count * channels + 1) / 2);
      yield return new(1, payload[..bytes], sample, sample, count);
      sample += count;
    }
  }

  private readonly record struct _Chunk(int Offset, int Length, int ExternalPadding, bool Video);

  private static IEnumerable<_Chunk> _Chunks(ReadOnlyMemory<byte> data) {
    var at = 64;
    while (data.Length - at >= 4) {
      var size = _U32(data.Span, at);
      if (size == 0) {
        if (data.Length - at != 4)
          throw new InvalidDataException("Unexpected bytes after the KSV1 end marker.");
        yield break;
      }
      if (size < 12 || size > data.Length - at || (size & 3) != 0)
        throw new InvalidDataException("Invalid KSV1 frame block size.");
      var end = at + (int)size;
      at += 4;
      var videoSeen = false;
      var audioSeen = false;
      while (at < end) {
        if (end - at < 8)
          throw new InvalidDataException("Truncated KSV1 chunk header.");
        var length = _U32(data.Span, at);
        var padding = (int)((4 - (length & 3)) & 3);
        if (length < 8 || (long)length + padding > end - at)
          throw new InvalidDataException("KSV1 chunk exceeds its frame block.");
        var flags = data.Span[at + 6];
        var descriptor = data.Span[at + 7];
        if (flags != 0 || descriptor > 3)
          throw new NotSupportedException("Unsupported KSV1 chunk flags.");
        var video = data.Span.Slice(at + 4, 2).SequenceEqual("XV"u8);
        var audio = data.Span.Slice(at + 4, 2).SequenceEqual("AA"u8);
        if (!video && !audio)
          throw new NotSupportedException("Unknown KSV1 chunk type: " + Encoding.ASCII.GetString(data.Span.Slice(at + 4, 2)));
        if ((video && videoSeen) || (audio && audioSeen))
          throw new NotSupportedException("Multiple KSV1 chunks of the same stream in one block.");
        videoSeen |= video;
        audioSeen |= audio;
        var payloadLength = (int)length - 8 - (audio ? descriptor : 0);
        if (payloadLength < 0)
          throw new InvalidDataException("KSV1 AA padding exceeds its payload.");
        yield return new(at + 8, payloadLength, padding, video);
        at += (int)length + padding;
      }
    }
    throw new InvalidDataException("Missing KSV1 end marker.");
  }

  private static bool _KeyFrame(ReadOnlySpan<byte> payload) {
    ReadOnlySpan<byte> marker = [0, 0, 1, 0xb6];
    var offset = payload.IndexOf(marker);
    if (offset < 0 || payload.Length - offset < 5)
      throw new InvalidDataException("KSV1 XV chunk has no complete MPEG-4 VOP header.");
    if (payload[(offset + 4)..].IndexOf(marker) >= 0)
      throw new NotSupportedException("Multiple MPEG-4 VOPs in one KSV1 XV chunk.");
    var codingType = payload[offset + 4] >> 6;
    if (codingType > 1)
      throw new NotSupportedException("KSV1 B/S-VOP timing is not supported.");
    return codingType == 0;
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
  private static uint _U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
