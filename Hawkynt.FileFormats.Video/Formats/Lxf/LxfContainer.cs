using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Lxf;

/// <summary>LXF, the native stream of Leitch/Harris VR and Nexio broadcast servers.</summary>
/// <remarks>
/// An LXF file is a run of packets, each behind a little-endian header that opens with <c>LEITCH</c> and two
/// zero bytes, its version (0 for the old layout, 1 for the "advanced" one), the header's own size — 60 or 72
/// bytes and always read from the packet, never assumed — and the packet type: 0 video, 1 audio, 2 segment.
/// The 32-bit words of a header sum to zero, which is its checksum. The first packet is a segment packet whose
/// 120-byte disk segment describes the clip: duration, video format and the number of audio tracks.
/// <para/>
/// A video packet holds one frame, preceded by optional metadata and VBI blocks whose sizes the header gives;
/// only the coded frame is handed out. An audio packet holds every enabled track of a stretch of 48 kHz PCM one
/// after the other (planar), each track the header's track size long. Video packets are numbered in order, as
/// FFmpeg's <c>lxf</c> demuxer numbers them; audio packets are timed by their start field, which version 1
/// counts in 720 kHz units (15 per audio sample) and version 0 in video fields.
/// </remarks>
[FormatMagicBytes([0x4C, 0x45, 0x49, 0x54, 0x43, 0x48, 0x00, 0x00])]
[FormatMimeType("video/x-lxf")]
public sealed class LxfContainer : IVideoContainerReader<LxfContainer> {

  internal const int IDENT_LENGTH = 8;
  internal const int MAXIMUM_HEADER_SIZE = 256;
  internal const int DISK_SEGMENT_SIZE = 120;
  internal const int SAMPLE_RATE = 48000;

  /// <summary>720 kHz ticks in a PAL and an NTSC frame, from the vendor's "New LXF Format" note.</summary>
  internal const long PAL_FRAME_TICKS = 28800;
  internal const long NTSC_FRAME_TICKS = 24024;

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Version { get; init; }
  public required int VideoFormat { get; init; }
  public required Rational FrameRate { get; init; }
  public required long DeclaredFrameCount { get; init; }
  public required int BitRateMegabits { get; init; }
  public required int AudioTracks { get; init; }
  public required int AudioChannels { get; init; }
  public required int AudioBits { get; init; }

  public static string PrimaryExtension => ".lxf";
  public static string[] FileExtensions => [".lxf"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= IDENT_LENGTH && header[..IDENT_LENGTH].SequenceEqual("LEITCH\0\0"u8) ? true : null;

  public static LxfContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static LxfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static LxfContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("LXF file not found.", file.FullName);

    return _Open(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Which codec a video format number of the disk segment or a video packet names.</summary>
  /// <remarks>0–9 from the vendor's VIDEO_FORMAT enum; 10–13, the AVC-Intra formats, only MediaInfo knows.</remarks>
  internal static (CodecTag Codec, string? CodecId) DescribeVideo(int format) => format switch {
    0 => (CodecTag.FromCharacters("MJPG"), "mjpeg"),
    1 => (CodecTag.FromCharacters("MPG1"), "mpeg1video"),
    2 or 3 or 9 => (CodecTag.FromCharacters("MPG2"), "mpeg2video"),
    4 => (CodecTag.FromCharacters("dvsd"), "dvvideo"),
    5 => (CodecTag.FromCharacters("dv25"), "dvvideo"),
    6 => (CodecTag.FromCharacters("dv50"), "dvvideo"),
    7 or 8 => (CodecTag.None, "rawvideo"),
    >= 10 and <= 13 => (CodecTag.FromCharacters("H264"), "h264"),
    _ => (CodecTag.None, null),
  };

  internal static string AudioCodecId(int bits) => bits switch {
    16 => "pcm_s16le_planar",
    20 => "pcm_lxf",
    24 => "pcm_s24le_planar",
    _ => "pcm_s32le_planar",
  };

  public static IReadOnlyList<MediaStreamInfo> Streams(LxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var (codec, codecId) = DescribeVideo(container.VideoFormat);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      CodecId = codecId,
      TimeBase = new(container.FrameRate.Denominator, container.FrameRate.Numerator),
      FrameRate = container.FrameRate,
      DeclaredFrameCount = container.DeclaredFrameCount,
    };
    if (container.AudioChannels == 0)
      return [video];

    return [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      CodecId = AudioCodecId(container.AudioBits),
      TimeBase = new(1, SAMPLE_RATE),
      SampleRate = SAMPLE_RATE,
      Channels = container.AudioChannels,
      BitsPerSample = container.AudioBits,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(LxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var frame = 0L;
    var fieldsPerSecond = container.FrameRate.Numerator * 2 / (double)container.FrameRate.Denominator;
    foreach (var packet in _Walk(container.Data))
      switch (packet.Type) {
        case 0: {
          var reordered = container.VideoFormat is 1 or 2 or 3 or 9 or (>= 10 and <= 13);
          var timestamp = frame++;
          yield return new(
            StreamIndex: 0,
            Data: container.Data.Slice(packet.PayloadOffset, packet.PayloadLength),
            PresentationTimestamp: reordered ? null : timestamp,
            DecodeTimestamp: timestamp,
            Duration: reordered ? null : 1,
            IsKeyFrame: packet.PictureType < 2);
          break;
        }
        case 1 when container.AudioChannels != 0: {
          var bytesPerSample = container.AudioBits == 20 ? 2.5 : container.AudioBits / 8;
          var start = container.Version == 0
            ? (long)Math.Round(packet.Start * SAMPLE_RATE / fieldsPerSecond)
            : packet.Start / 15;
          yield return new(
            StreamIndex: 1,
            Data: container.Data.Slice(packet.PayloadOffset, packet.PayloadLength),
            PresentationTimestamp: start,
            DecodeTimestamp: start,
            Duration: (long)(packet.TrackSize / bytesPerSample),
            IsKeyFrame: true);
          break;
        }
      }
  }

  public static IEnumerable<CodedPacket> ReadPackets(LxfContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(LxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var streams = Streams(container);
    var described = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < described.Length; ++i)
      described[i] = new(i, streams[i].Kind, streams[i].Codec);

    return new() {
      Duration = new Rational(container.FrameRate.Denominator, container.FrameRate.Numerator).Scale(container.DeclaredFrameCount),
      Streams = described,
    };
  }

  internal readonly record struct Packet(
    int Type, int Version, int HeaderOffset, int HeaderSize, int PayloadOffset, int PayloadLength,
    long Start, long Duration, uint Format, int PictureType, uint TrackMask, int TrackSize);

  /// <summary>
  /// Every packet of a file in order. A packet after the first that the end of the file cuts short ends the
  /// walk without being returned, as FFmpeg's demuxer drops it; a malformed header is refused.
  /// </summary>
  internal static IEnumerable<Packet> _Walk(ReadOnlyMemory<byte> data) {
    var at = 0;
    while (true) {
      var found = _FindIdent(data.Span, at);
      if (found < 0)
        yield break;

      if (_ReadHeader(data.Span, found, tolerateTruncation: found > 0) is not { } packet)
        yield break;

      yield return packet;
      at = packet.Type is 0 or 1 or 2 ? packet.PayloadOffset + packet.PayloadLength : packet.HeaderOffset + packet.HeaderSize;
    }
  }

  private static int _FindIdent(ReadOnlySpan<byte> data, int from) {
    if (from >= data.Length)
      return -1;

    var index = data[from..].IndexOf("LEITCH\0\0"u8);
    return index < 0 ? -1 : from + index;
  }

  /// <summary>Reads and checks the packet header at <paramref name="at"/>, which starts with the ident.</summary>
  internal static Packet ReadHeader(ReadOnlySpan<byte> data, int at) => _ReadHeader(data, at, false)!.Value;

  /// <summary>As <see cref="ReadHeader"/>; a packet running past the end gives null when <paramref name="tolerateTruncation"/> is set.</summary>
  private static Packet? _ReadHeader(ReadOnlySpan<byte> data, int at, bool tolerateTruncation) {
    if (data.Length - at < 16)
      throw new InvalidDataException($"An LXF packet header starts at byte {at}, but only {data.Length - at} byte(s) remain.");

    var version = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8)..]);
    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 12)..]);
    if (version > 1)
      throw new NotSupportedException($"LXF packet header version {version} is not one of the two the vendor documents.");
    if (size < (version == 1 ? 72u : 60u) || size > MAXIMUM_HEADER_SIZE || (size & 3) != 0)
      throw new InvalidDataException($"The LXF packet at byte {at} declares a {size}-byte header, which no LXF version uses.");
    if (size > data.Length - at)
      return tolerateTruncation ? null : throw new InvalidDataException($"The LXF packet header at byte {at} declares {size} bytes, which run past the {data.Length}-byte file.");

    // The header's words should sum to zero. FFmpeg only reports a mismatch and reads on, and so does this
    // reader: the payload sizes are checked against the file on their own, and a checksum the vendor's
    // tools got wrong should not cost the material. LxfWriter always writes a correct one.
    var header = data.Slice(at, (int)size);
    var type = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
    long start, duration;
    int p;
    if (version == 1) {
      start = BinaryPrimitives.ReadInt64LittleEndian(header[24..]);
      duration = BinaryPrimitives.ReadInt64LittleEndian(header[32..]);
      p = 40;
    } else {
      start = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
      duration = BinaryPrimitives.ReadInt32LittleEndian(header[28..]);
      p = 32;
    }

    long payload;
    uint format = 0, mask = 0;
    var trackSize = 0;
    var pictureType = 0;
    switch (type) {
      case 0: {
        format = BinaryPrimitives.ReadUInt32LittleEndian(header[p..]);
        pictureType = (int)(format >> 22 & 3);
        long video = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 4)..]);
        long vbi = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 12)..]);
        long metadata = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 20)..]);
        payload = metadata + vbi + video;
        var skipped = metadata + vbi;
        if (at + size + payload > data.Length)
          return tolerateTruncation ? null : throw new InvalidDataException($"The LXF video packet at byte {at} declares {payload} bytes, which run past the {data.Length}-byte file.");

        return new Packet(type, (int)version, at, (int)size, at + (int)size + (int)skipped, (int)video, start, duration, format, pictureType, 0, 0);
      }
      case 1: {
        if (version == 0)
          p += 8;
        format = BinaryPrimitives.ReadUInt32LittleEndian(header[p..]);
        mask = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 4)..]);
        var stride = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 8)..]);
        payload = (long)BitOperations.PopCount(mask) * stride;
        trackSize = (int)Math.Min(stride, int.MaxValue);
        break;
      }
      case 2: {
        var segmentFormat = BinaryPrimitives.ReadUInt32LittleEndian(header[p..]);
        payload = BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 4)..]);
        if (segmentFormat == 1)
          payload += BinaryPrimitives.ReadUInt32LittleEndian(header[(p + 8)..]);
        format = segmentFormat;
        break;
      }
      default:
        payload = 0;
        break;
    }

    if (at + size + payload > data.Length)
      return tolerateTruncation ? null : throw new InvalidDataException($"The LXF packet at byte {at} declares {payload} payload bytes, which run past the {data.Length}-byte file.");

    return new Packet(type, (int)version, at, (int)size, at + (int)size, (int)payload, start, duration, format, pictureType, mask, trackSize);
  }

  private static LxfContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < IDENT_LENGTH || !span[..IDENT_LENGTH].SequenceEqual("LEITCH\0\0"u8))
      throw new NotSupportedException("The file does not begin with the LXF LEITCH ident.");

    var first = ReadHeader(span, 0);
    if (first.Type != 2 || first.Format > 1)
      throw new InvalidDataException("An LXF file opens with a segment packet; this one does not.");
    if (first.PayloadLength < DISK_SEGMENT_SIZE || BinaryPrimitives.ReadUInt32LittleEndian(span[(first.HeaderOffset + (first.Version == 1 ? 44 : 36))..]) != DISK_SEGMENT_SIZE)
      throw new InvalidDataException($"The LXF segment packet must carry a {DISK_SEGMENT_SIZE}-byte disk segment.");

    var segment = span.Slice(first.PayloadOffset, DISK_SEGMENT_SIZE);
    var duration = BinaryPrimitives.ReadUInt32LittleEndian(segment[32..]);
    var videoParameters = BinaryPrimitives.ReadUInt32LittleEndian(segment[40..]);
    var timecodeType = segment[60];
    var diskParameters = BinaryPrimitives.ReadUInt32LittleEndian(segment[116..]);
    var tracks = (int)(diskParameters >> 2 & 0xF);
    var videoFormat = (int)(videoParameters & 0xF);

    // Walk every header once: it validates the whole file before any payload is handed out and finds the
    // first video and audio packets, whose headers settle the frame rate and the audio layout.
    long? frameTicks = null;
    int channels = 0, bits = 0;
    var version = first.Version;
    foreach (var packet in _Walk(data)) {
      if (packet.Type == 0 && frameTicks == null)
        frameTicks = packet.Duration;
      if (packet.Type == 1 && bits == 0) {
        bits = (int)(packet.Format >> 6 & 0x3F);
        if (bits != (int)(packet.Format & 0x3F))
          throw new NotSupportedException($"LXF audio of {packet.Format & 0x3F} bits stuffed into {bits}-bit samples is not supported.");
        if (bits is not (16 or 20 or 24 or 32))
          throw new NotSupportedException($"LXF audio samples are 16, 20, 24 or 32 bits; this file uses {bits}.");

        channels = BitOperations.PopCount(packet.TrackMask);
      }
    }

    var ntsc = version == 1
      ? frameTicks == NTSC_FRAME_TICKS
      : timecodeType is 0 or 1;
    return new() {
      Data = data,
      Version = version,
      VideoFormat = videoFormat,
      FrameRate = ntsc ? new(30000, 1001) : new(25, 1),
      DeclaredFrameCount = duration,
      BitRateMegabits = (int)(videoParameters >> 14 & 0xFF),
      AudioTracks = tracks,
      AudioChannels = channels != 0 ? channels : tracks,
      AudioBits = bits != 0 ? bits : 16,
    };
  }
}
