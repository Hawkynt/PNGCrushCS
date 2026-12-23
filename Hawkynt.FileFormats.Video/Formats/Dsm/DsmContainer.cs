using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Dsm;

/// <summary>Demultiplexes DirectShow Media (DSM), the container of Gabest's DirectShow filters (MPC-HC).</summary>
/// <remarks>
/// Implemented from Gabest's specification <c>dsm.txt</c> (2005): a run of packets, each opened by the
/// sync word <c>DSMS</c>, a byte of packet type (high five bits) and size-field length (low three bits,
/// one to eight bytes), then the big-endian size. A file starts with a FileInfo packet; MediaType
/// packets describe the streams with whole DirectShow media types; Sample packets carry the data with
/// 100 ns timestamps of zero to seven bytes and a sign; Chapters, Resource and SyncPoints packets may
/// come before or after the samples. See SPEC.md beside this file.
/// <para/>
/// A stream's whole media type (major type, subtype, flags, format type and format block) travels as
/// its container-private data, so a remux restates it exactly. The common format blocks are also read
/// into the stream description: VIDEOINFOHEADER, VIDEOINFOHEADER2 and MPEG2VIDEOINFO for the picture
/// size, frame time and codec, WAVEFORMATEX for the audio format. As in AVI, a video stream's codec
/// private data is its BITMAPINFOHEADER with whatever follows it and an audio stream's is its whole
/// WAVEFORMATEX; an MPEG2VIDEOINFO's is its sequence header.
/// </remarks>
[FormatMimeType("video/x-dsm")]
public sealed class DsmContainer : IVideoContainerReader<DsmContainer> {

  internal static readonly byte[] SyncWord = "DSMS"u8.ToArray();
  internal const byte Version = 1;

  internal const int FileInfoType = 0;
  internal const int StreamInfoType = 1;
  internal const int MediaTypeType = 2;
  internal const int ChaptersType = 3;
  internal const int SampleType = 4;
  internal const int SyncPointsType = 5;
  internal const int ResourceType = 6;

  internal static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
  internal static readonly Guid MediaTypeAudio = new("73647561-0000-0010-8000-00AA00389B71");
  internal static readonly Guid MediaTypeText = new("73747874-0000-0010-8000-00AA00389B71");
  internal static readonly Guid MediaTypeSubtitle = new("E487EB08-6B26-4BE9-9DD3-993434D313FD");
  internal static readonly Guid MediaTypeStream = new("E436EB83-524F-11CE-9F53-0020AF0BA770");
  internal static readonly Guid FormatVideoInfo = new("05589F80-C356-11CE-BF01-00AA0055595A");
  internal static readonly Guid FormatVideoInfo2 = new("F72A76A0-EB0A-11D0-ACE4-0000C0CC16BA");
  internal static readonly Guid FormatMpeg2Video = new("E06D80E3-DB46-11CF-B4D1-00805F6CBBEA");
  internal static readonly Guid FormatWaveFormatEx = new("05589F81-C356-11CE-BF01-00AA0055595A");
  internal static readonly Guid FormatNone = new("0F6417D6-C318-11D0-A43F-00A0C9223196");

  /// <summary>The tail every FourCC- or format-tag-based DirectShow subtype shares.</summary>
  private static readonly byte[] _FourCcTail = [0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];

  internal static readonly Rational HundredNanoseconds = new(1, 10_000_000);

  /// <summary>One packet header: its type, where its payload starts and how long it is.</summary>
  internal readonly record struct PacketHeader(int Type, long Start, long PayloadAt, long Length);

  /// <summary>A chapter: its start in 100 ns and its name.</summary>
  public readonly record struct Chapter(long Time, string Name);

  /// <summary>An attached resource (a font, a picture …).</summary>
  public sealed record Resource(int Compression, string Name, string Description, string MimeType, ReadOnlyMemory<byte> Data);

  /// <summary>A seek point: from <see cref="Time"/> on, decoding may start at file position <see cref="Position"/>.</summary>
  public readonly record struct SyncPoint(long Time, long Position);

  private readonly MediaStreamInfo[] _streams;
  private readonly Dictionary<int, int> _indexOfId = [];

  private DsmContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var span = data.Span;
    if (MatchesSignature(span) != true)
      throw new NotSupportedException("The file does not begin with a DSM FileInfo packet (\"DSMS\" and packet type 0).");

    var fileInfo = new List<(string, string)>();
    var streamInfo = new Dictionary<int, List<(string, string)>>();
    var mediaTypes = new SortedDictionary<int, ReadOnlyMemory<byte>>();
    var chapters = new List<Chapter>();
    var resources = new List<Resource>();
    var syncPoints = new List<SyncPoint>();
    var chapterPayloads = new List<ReadOnlyMemory<byte>>();
    var resourcePayloads = new List<ReadOnlyMemory<byte>>();
    long at = 0;
    var samples = 0;
    while (at < span.Length) {
      var header = ReadHeader(span, at) ?? throw new InvalidDataException($"The DSM packet at byte {at} is malformed or runs past the end of the file.");
      var payload = data.Slice((int)header.PayloadAt, (int)header.Length);
      switch (header.Type) {
        case FileInfoType:
          if (payload.Length < 1)
            throw new InvalidDataException("The DSM FileInfo packet is empty.");
          if (payload.Span[0] > Version)
            throw new NotSupportedException($"DSM version {payload.Span[0]} is newer than version {Version}, which this reader implements.");
          this.FileVersion = payload.Span[0];
          fileInfo.AddRange(ReadPairs(payload.Span[1..]));
          break;
        case StreamInfoType:
          if (payload.Length < 1)
            throw new InvalidDataException("The DSM StreamInfo packet is empty.");
          if (!streamInfo.TryGetValue(payload.Span[0], out var list))
            streamInfo[payload.Span[0]] = list = [];
          list.AddRange(ReadPairs(payload.Span[1..]));
          break;
        case MediaTypeType:
          if (payload.Length < 1 + 52)
            throw new InvalidDataException($"A DSM MediaType packet is at least 53 bytes; this one is {payload.Length}.");
          if (mediaTypes.ContainsKey(payload.Span[0]))
            throw new InvalidDataException($"DSM stream {payload.Span[0]} has two media types; the specification allows one.");
          mediaTypes[payload.Span[0]] = payload[1..];
          break;
        case ChaptersType:
          chapters.AddRange(ReadChapters(payload.Span));
          chapterPayloads.Add(payload);
          break;
        case SampleType:
          if (payload.Length < 2)
            throw new InvalidDataException($"The DSM sample at byte {at} is shorter than its stream id and flags.");
          ++samples;
          break;
        case SyncPointsType:
          syncPoints.AddRange(ReadSyncPoints(payload.Span));
          break;
        case ResourceType:
          resources.Add(ReadResource(payload));
          resourcePayloads.Add(payload);
          break;
      }

      at = header.PayloadAt + header.Length;
    }

    if (mediaTypes.Count == 0)
      throw new InvalidDataException("The DSM file declares no MediaType packet; the specification requires one per stream.");

    var streams = new List<MediaStreamInfo>();
    foreach (var (id, mediaType) in mediaTypes) {
      this._indexOfId[id] = streams.Count;
      streams.Add(DescribeStream(streams.Count, id, mediaType, streamInfo.GetValueOrDefault(id)));
    }

    this._streams = [.. streams];
    this.FileInfo = fileInfo;
    this.StreamInfo = streamInfo;
    this.Chapters = chapters;
    this.Resources = resources;
    this.SyncPoints = syncPoints;
    this.SampleCount = samples;
    this._chapterPayloads = chapterPayloads;
    this._resourcePayloads = resourcePayloads;
  }

  private readonly List<ReadOnlyMemory<byte>> _chapterPayloads;
  private readonly List<ReadOnlyMemory<byte>> _resourcePayloads;

  public ReadOnlyMemory<byte> Data { get; }
  public int FileVersion { get; }
  public IReadOnlyList<(string Id, string Value)> FileInfo { get; }
  public IReadOnlyDictionary<int, List<(string Id, string Value)>> StreamInfo { get; }
  public IReadOnlyList<Chapter> Chapters { get; }
  public IReadOnlyList<Resource> Resources { get; }
  public IReadOnlyList<SyncPoint> SyncPoints { get; }
  public int SampleCount { get; }

  /// <summary>The DSM stream id of each stream, by stream index.</summary>
  public int IdOf(int streamIndex) {
    foreach (var (id, index) in this._indexOfId)
      if (index == streamIndex)
        return id;
    return -1;
  }

  public static string PrimaryExtension => ".dsm";
  public static string[] FileExtensions => [".dsm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 6 && header[..4].SequenceEqual(SyncWord) && header[4] >> 3 == FileInfoType ? true : null;

  public static DsmContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static DsmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static DsmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DSM file not found.", file.FullName);
    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DsmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(DsmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    string? title = null, encodedBy = null;
    DateTimeOffset? date = null;
    var texts = new List<TextMetadataEntry>();
    foreach (var (id, value) in container.FileInfo) {
      texts.Add(new(id, value));
      switch (id) {
        case "TITL":
          title ??= value;
          break;
        case "MUXR":
        case "APPL":
          encodedBy ??= value;
          break;
        case "DATE" when DateTimeOffset.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed):
          date ??= parsed;
          break;
      }
    }

    var streams = new List<MediaStreamMetadata>();
    foreach (var s in container._streams)
      streams.Add(new(s.Index, s.Kind, s.Codec, s.Language, s.Name));

    var entries = new List<ContainerMetadataEntry>();
    foreach (var payload in container._chapterPayloads)
      entries.Add(new("DSM", "chapters", ChaptersType, payload));
    foreach (var payload in container._resourcePayloads)
      entries.Add(new("DSM", "resource", ResourceType, payload));
    foreach (var (id, pairs) in container.StreamInfo)
      if (container._indexOfId.TryGetValue(id, out var index))
        foreach (var (key, value) in pairs)
          entries.Add(new("DSM", key, StreamInfoType, Encoding.UTF8.GetBytes(value), index));

    var covers = new List<CoverArt>();
    foreach (var resource in container.Resources)
      if (resource.Compression == 0 && resource.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        covers.Add(new(resource.Data.ToArray(), resource.MimeType, resource.Description, resource.Name));

    return new() {
      Title = title, EncodedBy = encodedBy, CreationTime = date, TextEntries = texts, Streams = streams,
      ContainerEntries = entries, CoverArt = covers,
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(DsmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(0);
  }

  /// <summary>Walks the packets from the sync point that covers <paramref name="time"/> (100 ns), or from the start where there is none.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(DsmContainer container, long time) {
    ArgumentNullException.ThrowIfNull(container);
    long position = 0;
    foreach (var point in container.SyncPoints)
      if (point.Time <= time)
        position = point.Position;
    return container._Walk(position);
  }

  private IEnumerable<CodedPacket> _Walk(long from) {
    var data = this.Data;
    var at = from;
    while (at < data.Length) {
      var header = ReadHeader(data.Span, at) ?? throw new InvalidDataException($"The DSM packet at byte {at} is malformed.");
      at = header.PayloadAt + header.Length;
      if (header.Type != SampleType)
        continue;

      var payload = data.Slice((int)header.PayloadAt, (int)header.Length);
      var span = payload.Span;
      var id = span[0];
      var flags = span[1];
      var sync = (flags & 0x80) != 0;
      var negative = (flags & 0x40) != 0;
      var timeLength = (flags >> 3) & 7;
      var durationLength = flags & 7;
      if (2 + timeLength + durationLength > span.Length)
        throw new InvalidDataException($"The DSM sample at byte {header.Start} is shorter than its timestamp fields.");

      long? time = null, duration = null;
      if (!(negative && timeLength == 0)) {
        var magnitude = (long)ReadBigEndian(span.Slice(2, timeLength));
        time = negative ? -magnitude : magnitude;
        duration = (long)ReadBigEndian(span.Slice(2 + timeLength, durationLength));
      }

      if (!this._indexOfId.TryGetValue(id, out var index))
        throw new InvalidDataException($"A DSM sample belongs to stream {id}, which has no media type.");

      yield return new(index, payload[(2 + timeLength + durationLength)..], time, time, duration, sync);
    }
  }

  /// <summary>Reads a packet header at <paramref name="at"/>, or null when it is malformed or runs past the end.</summary>
  internal static PacketHeader? ReadHeader(ReadOnlySpan<byte> span, long at) {
    if (at + 6 > span.Length || !span.Slice((int)at, 4).SequenceEqual(SyncWord))
      return null;

    var typeByte = span[(int)at + 4];
    var sizeLength = (typeByte & 7) + 1;
    var payloadAt = at + 5 + sizeLength;
    if (payloadAt > span.Length)
      return null;

    var length = ReadBigEndian(span.Slice((int)at + 5, sizeLength));
    if (length > (ulong)(span.Length - payloadAt))
      return null;

    return new(typeByte >> 3, at, payloadAt, (long)length);
  }

  internal static ulong ReadBigEndian(ReadOnlySpan<byte> bytes) {
    ulong value = 0;
    foreach (var b in bytes)
      value = (value << 8) | b;
    return value;
  }

  /// <summary>Reads four-character ids each followed by a zero-terminated UTF-8 string.</summary>
  internal static List<(string, string)> ReadPairs(ReadOnlySpan<byte> span) {
    var pairs = new List<(string, string)>();
    var at = 0;
    while (span.Length - at >= 5) {
      var id = Encoding.ASCII.GetString(span.Slice(at, 4));
      at += 4;
      var (value, used) = ReadString(span[at..]);
      at += used;
      pairs.Add((id, value));
    }

    if (at != span.Length)
      throw new InvalidDataException("A DSM id/string list ends inside an entry.");
    return pairs;
  }

  /// <summary>A zero-terminated UTF-8 string and the bytes it took (a missing terminator ends at the span's end).</summary>
  internal static (string Value, int Used) ReadString(ReadOnlySpan<byte> span) {
    var end = span.IndexOf((byte)0);
    return end < 0 ? (Encoding.UTF8.GetString(span), span.Length) : (Encoding.UTF8.GetString(span[..end]), end + 1);
  }

  internal static List<Chapter> ReadChapters(ReadOnlySpan<byte> span) {
    var result = new List<Chapter>();
    long time = 0;
    var at = 0;
    while (at < span.Length) {
      var flags = span[at++];
      var length = (flags >> 4) & 7;
      if (at + length > span.Length)
        throw new InvalidDataException("A DSM chapter's time delta runs past its packet.");
      var delta = (long)ReadBigEndian(span.Slice(at, length));
      time += (flags & 0x80) != 0 ? -delta : delta;
      at += length;
      var (name, used) = ReadString(span[at..]);
      at += used;
      result.Add(new(time, name));
    }

    return result;
  }

  internal static List<SyncPoint> ReadSyncPoints(ReadOnlySpan<byte> span) {
    var result = new List<SyncPoint>();
    long time = 0, position = 0;
    var at = 0;
    while (at < span.Length) {
      var flags = span[at++];
      var timeLength = (flags >> 4) & 7;
      var positionLength = (flags >> 1) & 7;
      if (at + timeLength + positionLength > span.Length)
        throw new InvalidDataException("A DSM sync point runs past its packet.");
      var delta = (long)ReadBigEndian(span.Slice(at, timeLength));
      time += (flags & 0x80) != 0 ? -delta : delta;
      position += (long)ReadBigEndian(span.Slice(at + timeLength, positionLength));
      at += timeLength + positionLength;
      result.Add(new(time, position));
    }

    return result;
  }

  internal static Resource ReadResource(ReadOnlyMemory<byte> payload) {
    var span = payload.Span;
    if (span.Length < 1)
      throw new InvalidDataException("The DSM Resource packet is empty.");
    var compression = span[0] >> 6;
    var at = 1;
    var (name, a) = ReadString(span[at..]);
    at += a;
    var (description, b) = ReadString(span[at..]);
    at += b;
    var (mime, c) = ReadString(span[at..]);
    at += c;
    return new(compression, name, description, mime, payload[at..]);
  }

  /// <summary>Describes a stream from its DirectShow media type.</summary>
  internal static MediaStreamInfo DescribeStream(int index, int id, ReadOnlyMemory<byte> mediaType, List<(string Id, string Value)>? info) {
    var span = mediaType.Span;
    var major = new Guid(span[..16]);
    var subtype = new Guid(span.Slice(16, 16));
    var formatType = new Guid(span.Slice(36, 16));
    var format = mediaType[52..];
    var f = format.Span;

    var kind = major == MediaTypeVideo ? MediaStreamKind.Video
      : major == MediaTypeAudio ? MediaStreamKind.Audio
      : major == MediaTypeText || major == MediaTypeSubtitle ? MediaStreamKind.Subtitle
      : MediaStreamKind.Data;
    var codec = FourCcOf(subtype) is { } tag ? new CodecTag(tag) : CodecTag.None;
    int width = 0, height = 0, bits = 0, rate = 0, channels = 0, sampleBits = 0;
    var frameRate = Rational.Unknown;
    ReadOnlyMemory<byte> codecPrivate = ReadOnlyMemory<byte>.Empty;

    var bitmapAt = formatType == FormatVideoInfo ? 48 : formatType == FormatVideoInfo2 || formatType == FormatMpeg2Video ? 72 : -1;
    if (kind == MediaStreamKind.Video && bitmapAt >= 0 && f.Length >= bitmapAt + 40) {
      var averageTime = BinaryPrimitives.ReadInt64LittleEndian(f[40..]);
      if (averageTime > 0)
        frameRate = new(10_000_000, averageTime);
      var bitmap = f[bitmapAt..];
      width = BinaryPrimitives.ReadInt32LittleEndian(bitmap[4..]);
      height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bitmap[8..]));
      bits = BinaryPrimitives.ReadUInt16LittleEndian(bitmap[14..]);
      var compression = BinaryPrimitives.ReadUInt32LittleEndian(bitmap[16..]);
      if (compression > 3)
        codec = new(compression);
      if (formatType == FormatMpeg2Video && f.Length >= 132) {
        var sequenceLength = BinaryPrimitives.ReadInt32LittleEndian(f[116..]);
        if (sequenceLength > 0 && 132 + sequenceLength <= f.Length)
          codecPrivate = format.Slice(132, sequenceLength);
      } else
        codecPrivate = format[bitmapAt..];
    } else if (kind == MediaStreamKind.Audio && formatType == FormatWaveFormatEx && f.Length >= 16) {
      var formatTag = BinaryPrimitives.ReadUInt16LittleEndian(f);
      channels = BinaryPrimitives.ReadUInt16LittleEndian(f[2..]);
      rate = BinaryPrimitives.ReadInt32LittleEndian(f[4..]);
      sampleBits = BinaryPrimitives.ReadUInt16LittleEndian(f[14..]);
      if (codec == CodecTag.None)
        codec = new(formatTag);
      codecPrivate = format;
    } else if (!format.IsEmpty)
      codecPrivate = format;

    string? language = null, name = null;
    if (info != null)
      foreach (var (key, value) in info) {
        if (key == "LANG")
          language ??= value;
        else if (key == "NAME")
          name ??= value;
      }

    return new() {
      Index = index, Kind = kind, Codec = codec, Handler = codec,
      TimeBase = HundredNanoseconds, FrameRate = frameRate,
      Width = width, Height = height, BitsPerPixel = bits,
      SampleRate = rate, Channels = channels, BitsPerSample = sampleBits,
      CodecPrivateData = codecPrivate, ContainerPrivateData = mediaType,
      Language = language, Name = name,
    };
  }

  /// <summary>The FourCC or format tag a DirectShow subtype is built from, or null for a subtype of another shape.</summary>
  internal static uint? FourCcOf(Guid subtype) {
    Span<byte> bytes = stackalloc byte[16];
    subtype.TryWriteBytes(bytes);
    return bytes[4..].SequenceEqual(_FourCcTail) ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : null;
  }

  /// <summary>The DirectShow subtype built from a FourCC or format tag.</summary>
  internal static Guid SubtypeOf(uint fourCc) {
    Span<byte> bytes = stackalloc byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, fourCc);
    _FourCcTail.CopyTo(bytes[4..]);
    return new(bytes);
  }
}
