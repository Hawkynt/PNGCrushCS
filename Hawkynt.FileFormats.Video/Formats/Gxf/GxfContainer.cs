using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Gxf;

/// <summary>General eXchange Format (SMPTE ST 360), the packet stream of Grass Valley's broadcast servers.</summary>
/// <remarks>
/// A GXF file is a run of packets, each opened by a 16-byte big-endian header — four zero bytes, a one, the
/// packet type, the packet length including the header, four reserved zero bytes and the trailer
/// <c>E1 E2</c>. The map packet (type <c>0xBC</c>) comes first and declares the material and its tracks;
/// media packets (<c>0xBF</c>) each carry one field or frame of one track behind a 16-byte media preamble
/// that names the track and gives its field number. Field locator tables (<c>0xFC</c>), the UMF packet
/// (<c>0xFD</c>) and the end-of-stream packet (<c>0xFB</c>) carry no essence and are passed over.
/// <para/>
/// Every timestamp is a field number on the material's virtual time line, so each stream's time base is
/// one field: half the frame duration of the frame-rate tag of the map's track descriptions, or
/// 1001/60000 where no track declares one, which is what SMPTE ST 360 prescribes for audio-only material.
/// Audio packets give the first and last valid sample of the packet in their field information, and only
/// that valid run is handed out, which is how FFmpeg's <c>gxf</c> demuxer reads them too.
/// <para/>
/// Detection goes by the map packet's leader rather than by the <c>.gxf</c> extension, which the unrelated
/// Grid eXchange File elevation format shares.
/// </remarks>
[FormatMagicBytes([0x00, 0x00, 0x00, 0x00, 0x01, 0xBC])]
[FormatMimeType("application/x-gxf")]
public sealed class GxfContainer : IVideoContainerReader<GxfContainer> {

  internal const int PACKET_HEADER_SIZE = 16;
  internal const int MEDIA_PREAMBLE_SIZE = 16;

  internal const byte PACKET_MAP = 0xBC;
  internal const byte PACKET_MEDIA = 0xBF;
  internal const byte PACKET_END_OF_STREAM = 0xFB;
  internal const byte PACKET_FIELD_LOCATOR = 0xFC;
  internal const byte PACKET_UMF = 0xFD;

  internal const byte MATERIAL_NAME = 0x40;
  internal const byte MATERIAL_FIRST_FIELD = 0x41;
  internal const byte MATERIAL_LAST_FIELD = 0x42;
  internal const byte MATERIAL_MARK_IN = 0x43;
  internal const byte MATERIAL_MARK_OUT = 0x44;
  internal const byte MATERIAL_SIZE = 0x45;

  internal const byte TRACK_NAME = 0x4C;
  internal const byte TRACK_AUXILIARY = 0x4D;
  internal const byte TRACK_VERSION = 0x4E;
  internal const byte TRACK_MPEG_AUXILIARY = 0x4F;
  internal const byte TRACK_FRAME_RATE = 0x50;
  internal const byte TRACK_LINES = 0x51;
  internal const byte TRACK_FIELDS_PER_FRAME = 0x52;

  /// <summary>The server path a material name is written under (SMPTE ST 360 clause 7.2.2).</summary>
  internal const string SERVER_PATH = "EXT:/PDR/default/";

  /// <summary>SMPTE ST 360 Table 9: the frame rates a track's frame-rate tag indexes, from one.</summary>
  internal static readonly Rational[] FrameRates = [
    new(60, 1), new(60000, 1001), new(50, 1), new(30, 1), new(30000, 1001), new(25, 1), new(24, 1), new(24000, 1001),
  ];

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required IReadOnlyList<GxfTrack> Tracks { get; init; }
  public required Rational FieldTimeBase { get; init; }
  public string? MaterialName { get; init; }
  public long? FirstField { get; init; }
  public long? LastField { get; init; }

  /// <summary>Where the first packet after the map, field locator and UMF packets starts.</summary>
  internal int BodyOffset { get; init; }

  public static string PrimaryExtension => ".gxf";
  public static string[] FileExtensions => [".gxf"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= PACKET_HEADER_SIZE && _IsPacketHeader(header) && header[5] == PACKET_MAP ? true : null;

  public static GxfContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static GxfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static GxfContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GXF file not found.", file.FullName);

    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(GxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var result = new MediaStreamInfo[container.Tracks.Count];
    for (var i = 0; i < result.Length; ++i) {
      var track = container.Tracks[i];
      var (kind, codec, codecId, bits) = Describe(track.MediaType);
      result[i] = new() {
        Index = i,
        Kind = kind,
        Codec = codec,
        CodecId = codecId,
        TimeBase = container.FieldTimeBase,
        FrameRate = kind == MediaStreamKind.Video ? track.FrameRate : Rational.Unknown,
        SampleRate = kind == MediaStreamKind.Audio ? 48000 : 0,
        Channels = kind == MediaStreamKind.Audio ? (track.MediaType == 17 ? 2 : 1) : 0,
        BitsPerSample = bits,
        Name = track.Name,
        ContainerPrivateData = new[] { track.MediaType, track.TrackId },
      };
    }

    return result;
  }

  public static IEnumerable<CodedPacket> ReadPackets(GxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container.Data;
    var at = container.BodyOffset;
    while (at < data.Length) {
      var (type, length, truncated) = _ReadPacketHeader(data.Span, at, tolerateTruncation: true);
      if (type == PACKET_MEDIA && length >= PACKET_HEADER_SIZE + MEDIA_PREAMBLE_SIZE) {
        var preamble = data.Span.Slice(at + PACKET_HEADER_SIZE, MEDIA_PREAMBLE_SIZE);
        var index = container._StreamOf(preamble[1]);
        var track = container.Tracks[index];
        var field = BinaryPrimitives.ReadUInt32BigEndian(preamble[2..]);
        var information = BinaryPrimitives.ReadUInt32BigEndian(preamble[6..]);
        var payloadAt = at + PACKET_HEADER_SIZE + MEDIA_PREAMBLE_SIZE;
        var payloadLength = length - PACKET_HEADER_SIZE - MEDIA_PREAMBLE_SIZE;
        var bytesPerSample = track.MediaType switch { 9 => 3, 10 => 2, _ => 0 };
        if (bytesPerSample != 0) {
          var first = (int)(information >> 16);
          var last = (int)(information & 0xFFFF);
          if (first <= last && (long)last * bytesPerSample <= payloadLength) {
            payloadAt += first * bytesPerSample;
            payloadLength = (last - first) * bytesPerSample;
          }
        }

        var (kind, _, _, _) = Describe(track.MediaType);
        var reordered = IsMpeg(track.MediaType) || track.MediaType is 26 or 29;
        yield return new(
          StreamIndex: index,
          Data: data.Slice(payloadAt, payloadLength),
          PresentationTimestamp: reordered ? null : field,
          DecodeTimestamp: field,
          Duration: kind == MediaStreamKind.Video && track.FieldsPerFrame > 0 && !reordered ? track.FieldsPerFrame : null,
          IsKeyFrame: !truncated && (IsMpeg(track.MediaType) ? (information >> 24 & 0x03) == 1 : !reordered));
      }

      at += length;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(GxfContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(GxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var streams = Streams(container);
    var described = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < described.Length; ++i)
      described[i] = new(i, streams[i].Kind, streams[i].Codec);

    TimeSpan? duration = container is { FirstField: { } first, LastField: { } last } && last >= first && container.FieldTimeBase.IsKnown
      ? container.FieldTimeBase.Scale(last - first)
      : null;
    return new() { Title = container.MaterialName, Duration = duration, Streams = described };
  }

  /// <summary>What a SMPTE ST 360 media type carries, as FFmpeg's <c>gxf</c> demuxer maps it.</summary>
  internal static (MediaStreamKind Kind, CodecTag Codec, string? CodecId, int BitsPerSample) Describe(byte mediaType) => mediaType switch {
    3 or 4 => (MediaStreamKind.Video, CodecTag.FromCharacters("MJPG"), "mjpeg", 0),
    13 or 14 or 15 or 16 or 25 => (MediaStreamKind.Video, CodecTag.FromCharacters("dvsd"), "dvvideo", 0),
    11 or 12 or 20 => (MediaStreamKind.Video, CodecTag.FromCharacters("MPG2"), "mpeg2video", 0),
    22 or 23 => (MediaStreamKind.Video, CodecTag.FromCharacters("MPG1"), "mpeg1video", 0),
    9 => (MediaStreamKind.Audio, new CodecTag(1), "pcm_s24le", 24),
    10 => (MediaStreamKind.Audio, new CodecTag(1), "pcm_s16le", 16),
    17 => (MediaStreamKind.Audio, new CodecTag(0x2000), "ac3", 0),
    26 or 29 => (MediaStreamKind.Video, CodecTag.FromCharacters("H264"), "h264", 0),
    30 => (MediaStreamKind.Video, CodecTag.FromCharacters("AVdn"), "dnxhd", 0),
    7 or 8 or 24 => (MediaStreamKind.Data, CodecTag.None, "gxf_timecode", 0),
    _ => (MediaStreamKind.Unknown, CodecTag.None, null, 0),
  };

  internal static bool IsMpeg(byte mediaType) => mediaType is 11 or 12 or 20 or 22 or 23;

  private int _StreamOf(byte trackId) {
    for (var i = 0; i < this.Tracks.Count; ++i)
      if (this.Tracks[i].TrackId == trackId)
        return i;

    // _Open registered every track a media packet names, so this is unreachable for a container it built.
    throw new InvalidDataException($"GXF media packet names track {trackId}, which the file does not declare.");
  }

  private static bool _IsPacketHeader(ReadOnlySpan<byte> header)
    => header[0] == 0 && header[1] == 0 && header[2] == 0 && header[3] == 0 && header[4] == 1
       && header[10] == 0 && header[11] == 0 && header[12] == 0 && header[13] == 0
       && header[14] == 0xE1 && header[15] == 0xE2;

  /// <summary>
  /// Reads a packet header. With <paramref name="tolerateTruncation"/>, a media packet cut short by the end of
  /// the file (its preamble complete) is returned with the length that remains, as FFmpeg returns the bytes it
  /// could read and flags the packet corrupt.
  /// </summary>
  private static (byte Type, int Length, bool Truncated) _ReadPacketHeader(ReadOnlySpan<byte> data, int at, bool tolerateTruncation = false) {
    if (at > data.Length - PACKET_HEADER_SIZE)
      throw new InvalidDataException($"A GXF packet header starts at byte {at}, but only {data.Length - at} byte(s) remain.");

    var header = data.Slice(at, PACKET_HEADER_SIZE);
    if (!_IsPacketHeader(header))
      throw new InvalidDataException($"GXF lost packet synchronisation at byte {at}: no packet leader and trailer there.");

    var length = BinaryPrimitives.ReadUInt32BigEndian(header[6..]);
    if (length >> 24 != 0 || length < PACKET_HEADER_SIZE)
      throw new InvalidDataException($"The GXF packet at byte {at} declares a length of {length} bytes, which SMPTE ST 360 does not allow.");
    if (length > data.Length - at) {
      if (tolerateTruncation && header[5] == PACKET_MEDIA && data.Length - at >= PACKET_HEADER_SIZE + MEDIA_PREAMBLE_SIZE)
        return (header[5], data.Length - at, true);

      throw new InvalidDataException($"The GXF packet at byte {at} declares {length} bytes, which run past the {data.Length}-byte file.");
    }

    return (header[5], (int)length, false);
  }

  private static GxfContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < PACKET_HEADER_SIZE || !_IsPacketHeader(span) || span[5] != PACKET_MAP)
      throw new NotSupportedException("The file does not begin with a GXF map packet.");

    var (_, mapLength, _) = _ReadPacketHeader(span, 0);
    var map = span.Slice(PACKET_HEADER_SIZE, mapLength - PACKET_HEADER_SIZE);
    if (map.Length < 4 || map[0] != 0xE0 || map[1] != 0xFF)
      throw new NotSupportedException("The GXF map packet has an unknown version or an invalid preamble.");

    var at = 2;
    var materialLength = BinaryPrimitives.ReadUInt16BigEndian(map[at..]);
    at += 2;
    if (materialLength > map.Length - at)
      throw new InvalidDataException("The GXF material data section is longer than the map packet.");

    string? name = null;
    long? firstField = null, lastField = null;
    foreach (var (tag, value) in _Tags(map.Slice(at, materialLength)))
      switch (tag) {
        case MATERIAL_NAME:
          name = _Text(value);
          if (name.StartsWith(SERVER_PATH, StringComparison.Ordinal))
            name = name[SERVER_PATH.Length..];
          break;
        case MATERIAL_FIRST_FIELD when value.Length == 4:
          firstField = BinaryPrimitives.ReadUInt32BigEndian(value);
          break;
        case MATERIAL_LAST_FIELD when value.Length == 4:
          lastField = BinaryPrimitives.ReadUInt32BigEndian(value);
          break;
      }

    at += materialLength;
    if (at > map.Length - 2)
      throw new InvalidDataException("The GXF map packet ends before its track description section.");

    var trackSectionLength = BinaryPrimitives.ReadUInt16BigEndian(map[at..]);
    at += 2;
    if (trackSectionLength > map.Length - at)
      throw new InvalidDataException("The GXF track description section is longer than the map packet.");

    var tracks = new List<GxfTrack>();
    var section = map.Slice(at, trackSectionLength);
    var frameRate = Rational.Unknown;
    for (var t = 0; t + 4 <= section.Length;) {
      var type = section[t];
      var id = section[t + 1];
      var length = BinaryPrimitives.ReadUInt16BigEndian(section[(t + 2)..]);
      t += 4;
      if (length > section.Length - t)
        throw new InvalidDataException($"A GXF track description declares {length} bytes but only {section.Length - t} remain in its section.");

      var tags = section.Slice(t, length);
      t += length;
      if ((type & 0x80) == 0 || (id & 0xC0) != 0xC0)
        continue;

      var track = new GxfTrack { MediaType = (byte)(type & 0x7F), TrackId = (byte)(id & 0x3F) };
      foreach (var (tag, value) in _Tags(tags))
        switch (tag) {
          case TRACK_NAME:
            track = track with { Name = _Text(value) };
            break;
          case TRACK_FRAME_RATE when value.Length == 4:
            var index = BinaryPrimitives.ReadInt32BigEndian(value);
            track = track with { FrameRate = index is >= 1 and <= 8 ? FrameRates[index - 1] : Rational.Unknown };
            break;
          case TRACK_FIELDS_PER_FRAME when value.Length == 4:
            var fields = BinaryPrimitives.ReadInt32BigEndian(value);
            if (fields is 1 or 2)
              track = track with { FieldsPerFrame = fields };
            break;
          case TRACK_AUXILIARY when value.Length == 8:
            track = track with { Auxiliary = BinaryPrimitives.ReadUInt64LittleEndian(value) };
            break;
        }

      if (!frameRate.IsKnown && track.FrameRate.IsKnown)
        frameRate = track.FrameRate;
      if (!tracks.Exists(existing => existing.TrackId == track.TrackId))
        tracks.Add(track);
    }

    var fieldTimeBase = frameRate.IsKnown ? new Rational(frameRate.Denominator, frameRate.Numerator * 2) : new Rational(1001, 60000);

    // Skip the field locator table and the UMF packet, then walk every packet header once: that finds
    // tracks a media packet names that the map left out, and refuses a file that loses synchronisation
    // before a single payload is handed out.
    var body = mapLength;
    while (body < span.Length) {
      var (type, _, _) = _ReadPacketHeader(span, body);
      if (type is not (PACKET_FIELD_LOCATOR or PACKET_UMF))
        break;

      body += _ReadPacketHeader(span, body).Length;
    }

    for (var walk = body; walk < span.Length;) {
      var (type, length, _) = _ReadPacketHeader(span, walk, tolerateTruncation: true);
      if (type == PACKET_MEDIA) {
        if (length < PACKET_HEADER_SIZE + MEDIA_PREAMBLE_SIZE)
          throw new InvalidDataException($"The GXF media packet at byte {walk} is shorter than its media preamble.");

        var mediaType = span[walk + PACKET_HEADER_SIZE];
        var id = span[walk + PACKET_HEADER_SIZE + 1];
        if (!tracks.Exists(existing => existing.TrackId == id))
          tracks.Add(new() { MediaType = mediaType, TrackId = id });
      }

      walk += length;
    }

    return new() {
      Data = data,
      Tracks = tracks,
      FieldTimeBase = fieldTimeBase,
      MaterialName = name,
      FirstField = firstField,
      LastField = lastField,
      BodyOffset = body,
    };
  }

  /// <summary>The tag-length-value entries of a map section; a truncated last entry ends the walk.</summary>
  private static List<(byte Tag, byte[] Value)> _Tags(ReadOnlySpan<byte> section) {
    var result = new List<(byte, byte[])>();
    for (var at = 0; at + 2 <= section.Length;) {
      var tag = section[at];
      var length = section[at + 1];
      at += 2;
      if (length > section.Length - at)
        break;

      result.Add((tag, section.Slice(at, length).ToArray()));
      at += length;
    }

    return result;
  }

  private static string _Text(ReadOnlySpan<byte> value) {
    var end = value.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? value : value[..end]);
  }
}

/// <summary>One track of a GXF map packet's track description section.</summary>
public sealed record GxfTrack {
  /// <summary>The SMPTE ST 360 media type, without the high bit the map sets on it.</summary>
  public required byte MediaType { get; init; }

  /// <summary>The track number media packets refer to, without the two high bits the map sets on it.</summary>
  public required byte TrackId { get; init; }

  public string? Name { get; init; }
  public Rational FrameRate { get; init; } = Rational.Unknown;
  public int FieldsPerFrame { get; init; }
  public ulong? Auxiliary { get; init; }
}
