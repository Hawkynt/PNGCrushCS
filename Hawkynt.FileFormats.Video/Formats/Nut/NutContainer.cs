using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nut;

/// <summary>NUT, the open multimedia container of the MPlayer and FFmpeg developers (versions 2 to 4).</summary>
/// <remarks>
/// A NUT file opens with <c>"nut/multimedia container\0"</c>, then a main header, one stream header per stream and
/// optional info packets, each behind a 64-bit startcode, a variable-length forward pointer and closed by a CRC.
/// Frames follow syncpoints and carry no startcode: a one-byte frame code indexes the main header's table of 256
/// codes, which supplies the stream, the size, the timestamp delta and the flags, and fields after it carry what the
/// code leaves open. A timestamp is either a delta from the stream's last one, its low bits, or the whole value;
/// syncpoints reset every stream's last timestamp from one global time. Elision headers, bytes stripped from the
/// front of small frames, are put back on reading. Version 4 adds side and metadata inside frames, which are
/// skipped, and broadcast syncpoints with a transmit time.
/// <para/>
/// Decode timestamps are derived from presentation ones exactly as the specification and libnut do: each stream
/// keeps a reorder buffer of <c>decode_delay</c> timestamps, initialised to -1.
/// </remarks>
[FormatMagicBytes([0x6E, 0x75, 0x74, 0x2F, 0x6D, 0x75, 0x6C, 0x74, 0x69, 0x6D, 0x65, 0x64, 0x69, 0x61, 0x20, 0x63, 0x6F, 0x6E, 0x74, 0x61, 0x69, 0x6E, 0x65, 0x72, 0x00])]
[FormatMimeType("video/x-nut")]
public sealed class NutContainer : IVideoContainerReader<NutContainer> {

  internal const int MINIMUM_VERSION = 2;
  internal const int MAXIMUM_VERSION = 4;

  internal readonly record struct FrameCode(int Flags, int StreamId, int SizeMultiplier, int SizeLsb, int PtsDelta, int ReservedCount, int HeaderIndex);

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Version { get; init; }
  public int MinorVersion { get; init; }
  public required int MaximumDistance { get; init; }
  public required IReadOnlyList<Rational> TimeBases { get; init; }
  public required IReadOnlyList<NutStreamHeader> StreamHeaders { get; init; }
  public int MainFlags { get; init; }
  public string? Title { get; init; }
  public string? Author { get; init; }
  public string? Encoder { get; init; }

  internal FrameCode[] FrameCodes { get; init; } = [];
  internal byte[][] ElisionHeaders { get; init; } = [];
  internal int BodyOffset { get; init; }

  public static string PrimaryExtension => ".nut";
  public static string[] FileExtensions => [".nut"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= NutCodec.FileId.Length && header[..NutCodec.FileId.Length].SequenceEqual(NutCodec.FileId) ? true : null;

  public static NutContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static NutContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static NutContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NUT file not found.", file.FullName);

    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NutContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var result = new MediaStreamInfo[container.StreamHeaders.Count];
    for (var i = 0; i < result.Length; ++i) {
      var header = container.StreamHeaders[i];
      var timeBase = container.TimeBases[header.TimeBaseId];
      var (codecId, bits) = NutTags.Describe(header.Class, header.FourCc, header.FourCcLength);
      result[i] = new() {
        Index = i,
        Kind = header.Class switch {
          0 => MediaStreamKind.Video,
          1 => MediaStreamKind.Audio,
          2 => MediaStreamKind.Subtitle,
          3 => MediaStreamKind.Data,
          _ => MediaStreamKind.Unknown,
        },
        Codec = new(header.FourCc),
        CodecId = codecId,
        TimeBase = timeBase,
        FrameRate = header.Class == 0 && (header.Flags & 2) != 0 ? new(timeBase.Denominator, timeBase.Numerator) : Rational.Unknown,
        Width = header.Width,
        Height = header.Height,
        SampleRate = header.SampleRateDenominator is 0 or 1 ? header.SampleRateNumerator : (int)(header.SampleRateNumerator / header.SampleRateDenominator),
        Channels = header.Channels,
        BitsPerSample = bits,
        CodecPrivateData = header.CodecSpecificData,
      };
    }

    return result;
  }

  public static IEnumerable<CodedPacket> ReadPackets(NutContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container.Data;
    var streams = container.StreamHeaders;
    var lastPts = new long[streams.Count];
    var reorder = new long[streams.Count][];
    for (var i = 0; i < streams.Count; ++i)
      reorder[i] = _Filled(streams[i].DecodeDelay, -1);

    var synchronised = false;
    var at = container.BodyOffset;
    while (at < data.Length) {
      if (data.Span[at] == (byte)'N') {
        var (code, bodyAt, length) = _PacketHeader(data.Span, at);
        if (code == NutCodec.SYNCPOINT_STARTCODE) {
          var body = data.Span.Slice(bodyAt, length - 4);
          var p = 0;
          var (globalPts, globalBase) = container._ReadTimestamp(body, ref p);
          NutCodec.ReadV(body, ref p);
          for (var i = 0; i < streams.Count; ++i) {
            var target = container.TimeBases[streams[i].TimeBaseId];
            lastPts[i] = NutCodec.Convert(globalPts, globalBase.Numerator, globalBase.Denominator, target.Numerator, target.Denominator);
          }

          synchronised = true;
        } else if (code >> 56 != 'N')
          throw new InvalidDataException($"NUT byte {at} is neither a frame code nor a startcode.");

        at = bodyAt + length;
        continue;
      }

      if (!synchronised)
        throw new InvalidDataException($"A NUT frame starts at byte {at}, before any syncpoint.");

      var frame = container._ReadFrame(data, ref at, lastPts);
      var reorderBuffer = reorder[frame.StreamIndex];
      var dts = frame.PresentationTimestamp!.Value;
      for (var d = reorderBuffer.Length; d-- > 0;) {
        var cached = reorderBuffer[d];
        if (cached < dts) {
          reorderBuffer[d] = dts;
          dts = cached;
        }
      }

      yield return frame with { DecodeTimestamp = dts };
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NutContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(NutContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var streams = Streams(container);
    var described = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < described.Length; ++i)
      described[i] = new(i, streams[i].Kind, streams[i].Codec);

    return new() { Title = container.Title, Artist = container.Author, EncodedBy = container.Encoder, Streams = described };
  }

  private static long[] _Filled(int count, long value) {
    var result = new long[count];
    Array.Fill(result, value);
    return result;
  }

  /// <summary>A <c>t</c>: a timestamp in one of the main header's time bases, its index folded into the value.</summary>
  private (long Value, Rational TimeBase) _ReadTimestamp(ReadOnlySpan<byte> body, ref int at) {
    var coded = NutCodec.ReadV(body, ref at);
    var count = (ulong)this.TimeBases.Count;
    return ((long)(coded / count), this.TimeBases[(int)(coded % count)]);
  }

  private CodedPacket _ReadFrame(ReadOnlyMemory<byte> memory, ref int at, long[] lastPts) {
    var data = memory.Span;
    var start = at;
    var frameCode = this.FrameCodes[data[at++]];
    var flags = frameCode.Flags;
    if ((flags & NutCodec.FLAG_INVALID) != 0)
      throw new InvalidDataException($"NUT byte {start} holds frame code {data[start]}, which the main header marks invalid.");

    if ((flags & NutCodec.FLAG_CODED) != 0)
      flags ^= (int)Math.Min(NutCodec.ReadV(data, ref at), int.MaxValue);

    var stream = frameCode.StreamId;
    if ((flags & NutCodec.FLAG_STREAM_ID) != 0)
      stream = NutCodec.ReadSmall(data, ref at, this.StreamHeaders.Count - 1, "frame stream id");

    var header = this.StreamHeaders[stream];
    long pts;
    if ((flags & NutCodec.FLAG_CODED_PTS) != 0) {
      var coded = NutCodec.ReadV(data, ref at);
      var shift = header.MsbPtsShift;
      if (coded < 1UL << shift) {
        var mask = (1L << shift) - 1;
        var delta = lastPts[stream] - mask / 2;
        pts = (((long)coded - delta) & mask) + delta;
      } else
        pts = (long)(coded - (1UL << shift));
    } else
      pts = lastPts[stream] + frameCode.PtsDelta;

    var size = (long)frameCode.SizeLsb;
    if ((flags & NutCodec.FLAG_SIZE_MSB) != 0)
      size += frameCode.SizeMultiplier * (long)Math.Min(NutCodec.ReadV(data, ref at), int.MaxValue);
    if ((flags & NutCodec.FLAG_MATCH_TIME) != 0)
      NutCodec.ReadS(data, ref at);

    var headerIndex = frameCode.HeaderIndex;
    if ((flags & NutCodec.FLAG_HEADER_IDX) != 0)
      headerIndex = NutCodec.ReadSmall(data, ref at, 127, "frame header index");

    var reserved = frameCode.ReservedCount;
    if ((flags & NutCodec.FLAG_RESERVED) != 0)
      reserved = NutCodec.ReadSmall(data, ref at, 255, "frame reserved count");
    for (var i = 0; i < reserved; ++i)
      NutCodec.ReadV(data, ref at);

    if (headerIndex >= this.ElisionHeaders.Length)
      throw new InvalidDataException($"The NUT frame at byte {start} names elision header {headerIndex}, which the main header does not define.");
    if (size > 4096)
      headerIndex = 0;

    var elided = this.ElisionHeaders[headerIndex];
    size -= elided.Length;
    if (size < 0)
      throw new InvalidDataException($"The NUT frame at byte {start} is shorter than its {elided.Length}-byte elision header.");

    if ((flags & NutCodec.FLAG_CHECKSUM) != 0) {
      if (at > data.Length - 4)
        throw new InvalidDataException($"The NUT frame header at byte {start} runs past the end of the file.");

      var expected = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
      if (NutCodec.Crc(data[start..at]) != expected)
        throw new InvalidDataException($"The NUT frame header at byte {start} fails its checksum.");
      at += 4;
    }

    if (size > data.Length - at)
      throw new InvalidDataException($"The NUT frame at byte {start} declares {size} bytes, which run past the {data.Length}-byte file.");

    var payloadAt = at;
    var payloadLength = (int)size;
    if ((flags & NutCodec.FLAG_SM_DATA) != 0) {
      var p = 0;
      var region = data.Slice(payloadAt, payloadLength);
      _SkipSideOrMetaData(region, ref p);
      _SkipSideOrMetaData(region, ref p);
      payloadAt += p;
      payloadLength -= p;
    }

    at += (int)size;
    lastPts[stream] = pts;

    ReadOnlyMemory<byte> payload;
    if (elided.Length == 0)
      payload = memory.Slice(payloadAt, payloadLength);
    else {
      var joined = new byte[elided.Length + payloadLength];
      elided.CopyTo(joined, 0);
      data.Slice(payloadAt, payloadLength).CopyTo(joined.AsSpan(elided.Length));
      payload = joined;
    }

    return new(stream, payload, pts, null, IsKeyFrame: (flags & NutCodec.FLAG_KEY) != 0);
  }

  /// <summary>Skips one <c>sm_data</c> block of a version-4 frame: a count of name/value pairs.</summary>
  private static void _SkipSideOrMetaData(ReadOnlySpan<byte> region, ref int at) {
    var count = NutCodec.ReadSmall(region, ref at, region.Length, "side data count");
    for (var i = 0; i < count; ++i) {
      NutCodec.ReadVb(region, ref at);
      var value = NutCodec.ReadS(region, ref at);
      switch (value) {
        case -1:
          NutCodec.ReadVb(region, ref at);
          break;
        case -2:
          NutCodec.ReadVb(region, ref at);
          NutCodec.ReadVb(region, ref at);
          break;
        case -3:
          NutCodec.ReadS(region, ref at);
          break;
        case -4:
          NutCodec.ReadV(region, ref at);
          break;
        case < -4:
          NutCodec.ReadS(region, ref at);
          break;
      }
    }
  }

  /// <summary>Reads the packet header at <paramref name="at"/> and checks both of its checksums.</summary>
  /// <returns>The startcode, where the body starts and the forward pointer (body length including the CRC).</returns>
  private static (ulong Code, int BodyAt, int Length) _PacketHeader(ReadOnlySpan<byte> data, int at) {
    if (at > data.Length - 8)
      throw new InvalidDataException($"A NUT startcode at byte {at} runs past the end of the file.");

    var code = BinaryPrimitives.ReadUInt64BigEndian(data[at..]);
    var p = at + 8;
    var forward = NutCodec.ReadV(data, ref p);
    if (forward > 4096) {
      if (p > data.Length - 4)
        throw new InvalidDataException($"The NUT packet header at byte {at} runs past the end of the file.");
      if (NutCodec.Crc(data[at..p]) != BinaryPrimitives.ReadUInt32BigEndian(data[p..]))
        throw new InvalidDataException($"The NUT packet header at byte {at} fails its checksum.");
      p += 4;
    }

    if (forward < 4 || forward > (ulong)(data.Length - p))
      throw new InvalidDataException($"The NUT packet at byte {at} declares {forward} bytes, which do not fit the {data.Length}-byte file.");

    var length = (int)forward;
    if (NutCodec.Crc(data.Slice(p, length - 4)) != BinaryPrimitives.ReadUInt32BigEndian(data[(p + length - 4)..]))
      throw new InvalidDataException($"The NUT packet at byte {at} fails its checksum.");

    return (code, p, length);
  }

  private static NutContainer _Open(ReadOnlyMemory<byte> memory) {
    var data = memory.Span;
    if (data.Length < NutCodec.FileId.Length || !data[..NutCodec.FileId.Length].SequenceEqual(NutCodec.FileId))
      throw new NotSupportedException("The file does not begin with the NUT file id string.");

    var at = NutCodec.FileId.Length;
    var (code, bodyAt, length) = _PacketHeader(data, at);
    if (code != NutCodec.MAIN_STARTCODE)
      throw new InvalidDataException("A NUT file id string must be followed by the main header.");

    var main = data.Slice(bodyAt, length - 4);
    var p = 0;
    var version = NutCodec.ReadSmall(main, ref p, int.MaxValue, "version");
    if (version is < MINIMUM_VERSION or > MAXIMUM_VERSION)
      throw new NotSupportedException($"NUT version {version} is not one of the versions {MINIMUM_VERSION} to {MAXIMUM_VERSION} this reader knows.");

    var minor = version > 3 ? NutCodec.ReadSmall(main, ref p, int.MaxValue, "minor version") : 0;
    var streamCount = NutCodec.ReadSmall(main, ref p, 250, "stream count");
    if (streamCount == 0)
      throw new InvalidDataException("A NUT file declares no streams.");

    var maximumDistance = (int)Math.Min(NutCodec.ReadV(main, ref p), 65536);
    var timeBaseCount = NutCodec.ReadSmall(main, ref p, main.Length / 2, "time base count");
    if (timeBaseCount == 0)
      throw new InvalidDataException("A NUT main header declares no time base.");

    var timeBases = new Rational[timeBaseCount];
    for (var i = 0; i < timeBaseCount; ++i) {
      var numerator = NutCodec.ReadSmall(main, ref p, int.MaxValue, "time base numerator");
      var denominator = NutCodec.ReadSmall(main, ref p, int.MaxValue, "time base denominator");
      if (numerator == 0 || denominator == 0)
        throw new InvalidDataException("A NUT time base has a zero numerator or denominator.");
      timeBases[i] = new(numerator, denominator);
    }

    var codes = new FrameCode[256];
    int pts = 0, multiplier = 1, streamId = 0, headerIndex = 0;
    for (var i = 0; i < 256;) {
      var flags = NutCodec.ReadSmall(main, ref p, int.MaxValue, "frame code flags");
      var fields = NutCodec.ReadSmall(main, ref p, int.MaxValue, "frame code field count");
      if (fields > 0)
        pts = (int)Math.Clamp(NutCodec.ReadS(main, ref p), -16384, 16384);
      if (fields > 1)
        multiplier = NutCodec.ReadSmall(main, ref p, 16384, "size multiplier");
      if (fields > 2)
        streamId = NutCodec.ReadSmall(main, ref p, int.MaxValue, "frame code stream");
      var sizeLsb = fields > 3 ? NutCodec.ReadSmall(main, ref p, 16384, "size lsb") : 0;
      var reserved = fields > 4 ? NutCodec.ReadSmall(main, ref p, 255, "reserved count") : 0;
      var count = fields > 5 ? NutCodec.ReadSmall(main, ref p, 256, "frame code count") : multiplier - sizeLsb;
      if (fields > 6)
        NutCodec.ReadS(main, ref p);
      if (fields > 7)
        headerIndex = NutCodec.ReadSmall(main, ref p, 127, "frame code header index");
      for (var j = 8; j < fields; ++j)
        NutCodec.ReadV(main, ref p);

      if (count <= 0 || count > 256 - (i <= 'N' ? 1 : 0) - i)
        throw new InvalidDataException($"A NUT frame code run of {count} at code {i} does not fit the table.");
      if (streamId >= streamCount)
        throw new InvalidDataException($"A NUT frame code names stream {streamId} of {streamCount}.");

      for (var j = 0; j < count; ++j, ++i) {
        if (i == 'N') {
          codes[i] = new(NutCodec.FLAG_INVALID, 0, 1, 0, 0, 0, 0);
          --j;
          continue;
        }

        codes[i] = new(flags, streamId, multiplier, sizeLsb + j, pts, reserved, headerIndex);
      }
    }

    var elision = new List<byte[]> { Array.Empty<byte>() };
    if (main.Length > p) {
      var headerCount = NutCodec.ReadSmall(main, ref p, 127, "elision header count") + 1;
      var budget = 1024;
      for (var i = 1; i < headerCount; ++i) {
        var header = NutCodec.ReadVb(main, ref p);
        if (header.Length is 0 or > 255 || header.Length > budget)
          throw new InvalidDataException($"NUT elision header {i} is {header.Length} bytes long, which the specification does not allow.");
        budget -= header.Length;
        elision.Add(header.ToArray());
      }
    }

    var mainFlags = version > 3 && main.Length > p ? (int)Math.Min(NutCodec.ReadV(main, ref p), int.MaxValue) : 0;
    at = bodyAt + length;

    var headers = new NutStreamHeader?[streamCount];
    string? title = null, author = null, encoder = null;
    var body = -1;
    while (at < data.Length && body < 0) {
      if (data[at] != (byte)'N')
        throw new InvalidDataException($"NUT byte {at} should start a header packet or a syncpoint.");

      (code, bodyAt, length) = _PacketHeader(data, at);
      var packet = data.Slice(bodyAt, length - 4);
      switch (code) {
        case NutCodec.SYNCPOINT_STARTCODE:
          body = at;
          continue;
        case NutCodec.STREAM_STARTCODE: {
          var header = _ReadStreamHeader(packet, streamCount, timeBaseCount);
          if (headers[header.Id] != null)
            throw new InvalidDataException($"NUT stream {header.Id} has two stream headers.");
          headers[header.Id] = header;
          break;
        }
        case NutCodec.INFO_STARTCODE:
          _ReadInfo(packet, timeBaseCount, ref title, ref author, ref encoder);
          break;
      }

      at = bodyAt + length;
    }

    for (var i = 0; i < streamCount; ++i)
      if (headers[i] == null)
        throw new InvalidDataException($"NUT stream {i} has no stream header before the first syncpoint.");

    return new() {
      Data = memory,
      Version = version,
      MinorVersion = minor,
      MaximumDistance = maximumDistance,
      TimeBases = timeBases,
      StreamHeaders = headers!,
      MainFlags = mainFlags,
      Title = title,
      Author = author,
      Encoder = encoder,
      FrameCodes = codes,
      ElisionHeaders = [.. elision],
      BodyOffset = body < 0 ? data.Length : body,
    };
  }

  private static NutStreamHeader _ReadStreamHeader(ReadOnlySpan<byte> packet, int streamCount, int timeBaseCount) {
    var p = 0;
    var id = NutCodec.ReadSmall(packet, ref p, streamCount - 1, "stream id");
    var streamClass = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "stream class");
    var fourCc = NutCodec.ReadVb(packet, ref p);
    if (fourCc.Length is not (2 or 4))
      throw new InvalidDataException($"A NUT fourcc is 2 or 4 bytes long; stream {id} has {fourCc.Length}.");

    var tag = fourCc.Length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(fourCc) : BinaryPrimitives.ReadUInt32LittleEndian(fourCc);
    var timeBaseId = NutCodec.ReadSmall(packet, ref p, timeBaseCount - 1, "time base id");
    var shift = NutCodec.ReadSmall(packet, ref p, 15, "msb_pts_shift");
    var maxPtsDistance = (long)Math.Min(NutCodec.ReadV(packet, ref p), long.MaxValue);
    var decodeDelay = NutCodec.ReadSmall(packet, ref p, 999, "decode delay");
    var flags = (int)Math.Min(NutCodec.ReadV(packet, ref p), int.MaxValue);
    var specific = NutCodec.ReadVb(packet, ref p).ToArray();
    var header = new NutStreamHeader {
      Id = id, Class = streamClass, FourCc = tag, FourCcLength = fourCc.Length, TimeBaseId = timeBaseId, MsbPtsShift = shift,
      MaxPtsDistance = maxPtsDistance, DecodeDelay = decodeDelay, Flags = flags, CodecSpecificData = specific,
    };
    switch (streamClass) {
      case 0:
        return header with {
          Width = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "width"),
          Height = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "height"),
          SampleWidth = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "sample width"),
          SampleHeight = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "sample height"),
          ColorspaceType = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "colorspace"),
        };
      case 1:
        return header with {
          SampleRateNumerator = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "sample rate numerator"),
          SampleRateDenominator = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "sample rate denominator"),
          Channels = NutCodec.ReadSmall(packet, ref p, int.MaxValue, "channel count"),
        };
      default:
        return header;
    }
  }

  /// <summary>Picks the file-wide Title, Author and Encoder out of an info packet; everything else is skipped.</summary>
  private static void _ReadInfo(ReadOnlySpan<byte> packet, int timeBaseCount, ref string? title, ref string? author, ref string? encoder) {
    var p = 0;
    var streamPlusOne = NutCodec.ReadV(packet, ref p);
    var chapter = NutCodec.ReadS(packet, ref p);
    NutCodec.ReadV(packet, ref p);
    NutCodec.ReadV(packet, ref p);
    var count = NutCodec.ReadSmall(packet, ref p, packet.Length, "info entry count");
    for (var i = 0; i < count; ++i) {
      var name = Encoding.UTF8.GetString(NutCodec.ReadVb(packet, ref p));
      var value = NutCodec.ReadS(packet, ref p);
      string? text = null;
      switch (value) {
        case -1:
          text = Encoding.UTF8.GetString(NutCodec.ReadVb(packet, ref p));
          break;
        case -2:
          var type = Encoding.UTF8.GetString(NutCodec.ReadVb(packet, ref p));
          var bytes = NutCodec.ReadVb(packet, ref p);
          if (type == "UTF-8")
            text = Encoding.UTF8.GetString(bytes);
          break;
        case -3:
          NutCodec.ReadS(packet, ref p);
          break;
        case -4:
          NutCodec.ReadV(packet, ref p);
          break;
        case < -4:
          NutCodec.ReadS(packet, ref p);
          break;
      }

      if (text == null || streamPlusOne != 0 || chapter != 0)
        continue;

      // The spec names Title, Author and Encoder; FFmpeg's muxer writes its own lower-case keys (title,
      // encoder) and Author for the artist.
      switch (name.ToLowerInvariant()) {
        case "title": title = text; break;
        case "author" or "artist": author = text; break;
        case "encoder": encoder = text; break;
      }
    }
  }
}

/// <summary>One NUT stream header.</summary>
public sealed record NutStreamHeader {
  public required int Id { get; init; }
  public required int Class { get; init; }
  public required uint FourCc { get; init; }
  public required int FourCcLength { get; init; }
  public required int TimeBaseId { get; init; }
  public required int MsbPtsShift { get; init; }
  public required long MaxPtsDistance { get; init; }
  public required int DecodeDelay { get; init; }
  public required int Flags { get; init; }
  public required ReadOnlyMemory<byte> CodecSpecificData { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public int SampleWidth { get; init; }
  public int SampleHeight { get; init; }
  public int ColorspaceType { get; init; }
  public int SampleRateNumerator { get; init; }
  public int SampleRateDenominator { get; init; }
  public int Channels { get; init; }
}
