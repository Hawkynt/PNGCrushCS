using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nut;

/// <summary>Writes a version-3 NUT file with syncpoints and a closing index.</summary>
/// <remarks>
/// The main header's frame code table is the simplest the specification allows: codes 0 and 255 (and 78, which
/// is always <c>'N'</c>) are invalid and every other code stores the stream, the full timestamp and the size in
/// the frame header, its key flag and checksum flag switched in through <c>coded_flags</c>. There are no elision
/// headers, so every frame is stored whole. A checksum follows a frame header exactly when the specification asks
/// for one: the frame is larger than twice <c>max_distance</c> or its timestamp is further than
/// <c>max_pts_distance</c> from its stream's last one.
/// <para/>
/// Packets are written in decode order across streams. A syncpoint, carrying the frame's decode time as the global
/// time, goes before the first frame, before a key frame whose stream's previous frame was not one, and wherever
/// the next frame would end beyond <c>max_distance</c> of the last syncpoint — the rules FFmpeg's muxer follows.
/// The index after the last frame lists every syncpoint and the first key frame of each stream after it. A
/// <see cref="VideoMetadata.Title"/>, artist and encoder go into a file-wide info packet.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class NutWriter : IVideoContainerWriter<NutWriter> {

  private const int _MAX_DISTANCE = 32768;
  private const int _MSB_PTS_SHIFT = 7;
  private const int _FRAME_CODE = 1;
  private const int _BASE_FLAGS = NutCodec.FLAG_CODED | NutCodec.FLAG_STREAM_ID | NutCodec.FLAG_CODED_PTS | NutCodec.FLAG_SIZE_MSB;

  private readonly MediaStreamInfo[] _streams;
  private readonly List<Rational> _timeBases = [];
  private readonly int[] _timeBaseIds;
  private readonly uint[] _tags;
  private readonly int[] _tagLengths;
  private readonly VideoMetadata _metadata;
  private readonly List<(CodedPacket Packet, long Pts, long Dts, int Order)> _packets = [];
  private bool _finished;

  private NutWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is 0 or > 250)
      throw new NotSupportedException($"A NUT file has 1 to 250 streams; {streams.Count} were supplied.");

    this._streams = [.. streams];
    this._metadata = metadata;
    this._timeBaseIds = new int[streams.Count];
    this._tags = new uint[streams.Count];
    this._tagLengths = new int[streams.Count];
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new NotSupportedException("NUT stream ids follow the stream indices 0, 1, 2, ….");

      var timeBase = _TimeBase(stream);
      var id = this._timeBases.IndexOf(timeBase);
      if (id < 0) {
        id = this._timeBases.Count;
        this._timeBases.Add(timeBase);
      }

      this._timeBaseIds[i] = id;
      (this._tags[i], this._tagLengths[i]) = _FourCc(stream);
      switch (stream.Kind) {
        case MediaStreamKind.Video when stream.Width <= 0 || stream.Height <= 0:
          throw new NotSupportedException($"A NUT video stream header records the width and height; stream {i} has {stream.Width}x{stream.Height}.");
        case MediaStreamKind.Audio when stream.SampleRate <= 0 || stream.Channels <= 0:
          throw new NotSupportedException($"A NUT audio stream header records the sample rate and channel count; stream {i} lacks one.");
        case MediaStreamKind.Unknown:
          throw new NotSupportedException($"NUT stream classes are video, audio, subtitle and data; stream {i} is none of them.");
      }
    }
  }

  public static string PrimaryExtension => ".nut";
  public static string[] FileExtensions => [".nut"];

  public static NutWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The NUT writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new InvalidDataException($"NUT has no stream {packet.StreamIndex}.");
    if ((packet.PresentationTimestamp ?? packet.DecodeTimestamp) is not { } pts)
      throw new InvalidDataException("NUT stores a presentation timestamp for every frame; the packet has none.");
    if (pts < 0)
      throw new NotSupportedException($"NUT timestamps are unsigned; the packet has presentation time {pts}.");

    this._packets.Add((packet, pts, packet.DecodeTimestamp ?? pts, this._packets.Count));
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The NUT writer has already been finished.");

    this._finished = true;
    var timeBases = new Rational[this._streams.Length];
    for (var i = 0; i < timeBases.Length; ++i)
      timeBases[i] = this._timeBases[this._timeBaseIds[i]];

    // Decode order across streams, comparing times exactly; ties keep the order the packets came in.
    this._packets.Sort((a, b) => {
      var x = (Int128)a.Dts * timeBases[a.Packet.StreamIndex].Numerator * timeBases[b.Packet.StreamIndex].Denominator;
      var y = (Int128)b.Dts * timeBases[b.Packet.StreamIndex].Numerator * timeBases[a.Packet.StreamIndex].Denominator;
      return x != y ? x.CompareTo(y) : a.Order.CompareTo(b.Order);
    });

    var delays = this._DecodeDelays();
    var output = new MemoryStream();
    output.Write(NutCodec.FileId);
    _WritePacket(output, NutCodec.MAIN_STARTCODE, this._MainHeader);
    for (var i = 0; i < this._streams.Length; ++i) {
      var index = i;
      _WritePacket(output, NutCodec.STREAM_STARTCODE, body => this._StreamHeader(body, index, delays[index]));
    }

    if (this._metadata.Title != null || this._metadata.Artist != null || this._metadata.EncodedBy != null)
      _WritePacket(output, NutCodec.INFO_STARTCODE, this._Info);

    var lastPts = new long[this._streams.Length];
    var lastWasKey = new bool[this._streams.Length];
    var keySyncpoint = new long?[this._streams.Length];
    var syncpoints = new List<long>();
    var firstKeyPts = new List<long?[]>();
    var lastSyncpoint = long.MinValue;
    var maxPts = (Value: -1L, Stream: 0);
    foreach (var (packet, pts, dts, _) in this._packets) {
      var stream = packet.StreamIndex;
      var size = packet.Data.Length;
      var store = syncpoints.Count == 0
                  || (packet.IsKeyFrame && !lastWasKey[stream])
                  || output.Position + size + 30 >= lastSyncpoint + _MAX_DISTANCE;
      if (store) {
        var position = output.Position;
        var back = long.MaxValue;
        foreach (var candidate in keySyncpoint)
          if (candidate is { } at)
            back = Math.Min(back, at);

        var globalPts = Math.Max(0, dts);
        _WritePacket(output, NutCodec.SYNCPOINT_STARTCODE, body => {
          NutCodec.WriteV(body, (ulong)globalPts * (ulong)this._timeBases.Count + (ulong)this._timeBaseIds[stream]);
          NutCodec.WriteV(body, back == long.MaxValue ? 0 : (ulong)((position - back) >> 4));
        });

        var source = timeBases[stream];
        for (var i = 0; i < lastPts.Length; ++i)
          lastPts[i] = NutCodec.Convert(globalPts, source.Numerator, source.Denominator, timeBases[i].Numerator, timeBases[i].Denominator);

        lastSyncpoint = position;
        syncpoints.Add(position);
        firstKeyPts.Add(new long?[this._streams.Length]);
      }

      if (packet.IsKeyFrame) {
        keySyncpoint[stream] = lastSyncpoint;
        firstKeyPts[^1][stream] ??= pts;
      }

      var header = new MemoryStream();
      header.WriteByte(_FRAME_CODE);
      var checksum = size > 2 * _MAX_DISTANCE || Math.Abs(pts - lastPts[stream]) > _MaxPtsDistance(timeBases[stream]);
      NutCodec.WriteV(header, (ulong)((packet.IsKeyFrame ? NutCodec.FLAG_KEY : 0) | (checksum ? NutCodec.FLAG_CHECKSUM : 0)));
      NutCodec.WriteV(header, (ulong)stream);
      NutCodec.WriteV(header, (ulong)pts + (1UL << _MSB_PTS_SHIFT));
      NutCodec.WriteV(header, (ulong)size);
      var bytes = header.ToArray();
      output.Write(bytes);
      if (checksum)
        _WriteUInt32BigEndian(output, NutCodec.Crc(bytes));
      output.Write(packet.Data.Span);

      lastPts[stream] = pts;
      lastWasKey[stream] = packet.IsKeyFrame;
      if (maxPts.Value < 0 || (Int128)pts * timeBases[stream].Numerator * timeBases[maxPts.Stream].Denominator
                              > (Int128)maxPts.Value * timeBases[maxPts.Stream].Numerator * timeBases[stream].Denominator)
        maxPts = (pts, stream);
    }

    this._WriteIndex(output, syncpoints, firstKeyPts, maxPts.Value < 0 ? 0 : maxPts.Value, maxPts.Stream);
    return output.ToArray();
  }

  /// <summary>
  /// The decode delay of each stream: the most frames that came before a frame in decode order and are presented
  /// after it — 0 without reordering, 1 for MPEG-style B frames, 2 for a B pyramid.
  /// </summary>
  private int[] _DecodeDelays() {
    var result = new int[this._streams.Length];
    var seen = new List<long>[this._streams.Length];
    for (var i = 0; i < seen.Length; ++i)
      seen[i] = [];

    foreach (var (packet, pts, _, _) in this._packets) {
      var earlier = seen[packet.StreamIndex];
      var later = 0;
      for (var k = earlier.Count - 1; k >= 0 && k >= earlier.Count - 64; --k)
        if (earlier[k] > pts)
          ++later;
      result[packet.StreamIndex] = Math.Max(result[packet.StreamIndex], later);
      earlier.Add(pts);
    }

    return result;
  }

  private static long _MaxPtsDistance(Rational timeBase)
    => Math.Max(1, timeBase.Denominator / Math.Max(1, timeBase.Numerator));

  private static Rational _TimeBase(MediaStreamInfo stream) {
    var timeBase = stream.TimeBase.IsKnown ? stream.TimeBase
      : stream.FrameRate.IsKnown ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
      : stream.Kind == MediaStreamKind.Audio && stream.SampleRate > 0 ? new Rational(1, stream.SampleRate)
      : Rational.Unknown;
    if (!timeBase.IsKnown || timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new NotSupportedException($"NUT needs a positive time base for stream {stream.Index}.");

    var a = timeBase.Numerator;
    var b = timeBase.Denominator;
    while (b != 0)
      (a, b) = (b, a % b);
    var reduced = new Rational(timeBase.Numerator / a, timeBase.Denominator / a);
    if (reduced.Numerator >= 1L << 31 || reduced.Denominator >= 1L << 31)
      throw new NotSupportedException($"NUT time bases have numerator and denominator below 2^31; stream {stream.Index} has {reduced}.");

    return reduced;
  }

  private static (uint Tag, int Length) _FourCc(MediaStreamInfo stream) {
    var pcm = stream.Kind == MediaStreamKind.Audio ? NutTags.ForPcm(stream) : 0;
    if (pcm != 0)
      return (pcm, 4);

    var tag = stream.Codec.Value;
    if (tag == 0)
      throw new NotSupportedException($"NUT identifies a codec by its fourcc; stream {stream.Index} ({stream.CodecId}) has none.");

    return stream.Kind == MediaStreamKind.Audio && tag <= 0xFFFF ? (tag, 2) : (tag, 4);
  }

  private void _MainHeader(MemoryStream body) {
    NutCodec.WriteV(body, 3);
    NutCodec.WriteV(body, (ulong)this._streams.Length);
    NutCodec.WriteV(body, _MAX_DISTANCE);
    NutCodec.WriteV(body, (ulong)this._timeBases.Count);
    foreach (var timeBase in this._timeBases) {
      NutCodec.WriteV(body, (ulong)timeBase.Numerator);
      NutCodec.WriteV(body, (ulong)timeBase.Denominator);
    }

    // Three runs, each stating all six fields: code 0 invalid, codes 1-254 (without 'N') generic, code 255 invalid.
    foreach (var (flags, count) in new[] { (NutCodec.FLAG_INVALID, 1), (_BASE_FLAGS, 253), (NutCodec.FLAG_INVALID, 1) }) {
      NutCodec.WriteV(body, (ulong)flags);
      NutCodec.WriteV(body, 6);
      NutCodec.WriteS(body, 0);
      NutCodec.WriteV(body, 1);
      NutCodec.WriteV(body, 0);
      NutCodec.WriteV(body, 0);
      NutCodec.WriteV(body, 0);
      NutCodec.WriteV(body, (ulong)count);
    }

    NutCodec.WriteV(body, 0);
  }

  private void _StreamHeader(MemoryStream body, int index, int decodeDelay) {
    var stream = this._streams[index];
    NutCodec.WriteV(body, (ulong)index);
    NutCodec.WriteV(body, stream.Kind switch {
      MediaStreamKind.Video => 0UL,
      MediaStreamKind.Audio => 1UL,
      MediaStreamKind.Subtitle => 2UL,
      _ => 3UL,
    });
    Span<byte> fourCc = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(fourCc, this._tags[index]);
    NutCodec.WriteVb(body, fourCc[..this._tagLengths[index]]);
    NutCodec.WriteV(body, (ulong)this._timeBaseIds[index]);
    NutCodec.WriteV(body, _MSB_PTS_SHIFT);
    NutCodec.WriteV(body, (ulong)_MaxPtsDistance(this._timeBases[this._timeBaseIds[index]]));
    NutCodec.WriteV(body, (ulong)decodeDelay);
    NutCodec.WriteV(body, 0);
    NutCodec.WriteVb(body, stream.CodecPrivateData.Span);
    switch (stream.Kind) {
      case MediaStreamKind.Video:
        NutCodec.WriteV(body, (ulong)stream.Width);
        NutCodec.WriteV(body, (ulong)stream.Height);
        NutCodec.WriteV(body, 0);
        NutCodec.WriteV(body, 0);
        NutCodec.WriteV(body, 0);
        break;
      case MediaStreamKind.Audio:
        NutCodec.WriteV(body, (ulong)stream.SampleRate);
        NutCodec.WriteV(body, 1);
        NutCodec.WriteV(body, (ulong)stream.Channels);
        break;
    }
  }

  private void _Info(MemoryStream body) {
    var entries = new List<(string Name, string Value)>();
    if (this._metadata.Title != null)
      entries.Add(("Title", this._metadata.Title));
    if (this._metadata.Artist != null)
      entries.Add(("Author", this._metadata.Artist));
    if (this._metadata.EncodedBy != null)
      entries.Add(("Encoder", this._metadata.EncodedBy));

    NutCodec.WriteV(body, 0);
    NutCodec.WriteS(body, 0);
    NutCodec.WriteV(body, 0);
    NutCodec.WriteV(body, 0);
    NutCodec.WriteV(body, (ulong)entries.Count);
    foreach (var (name, value) in entries) {
      NutCodec.WriteVb(body, Encoding.UTF8.GetBytes(name));
      NutCodec.WriteS(body, -1);
      NutCodec.WriteVb(body, Encoding.UTF8.GetBytes(value));
    }
  }

  /// <summary>
  /// The index: the largest timestamp, every syncpoint's position as a delta in 16-byte units, and per stream the
  /// run-length coded key frame flags of the syncpoints with the first key frame's timestamp before each, the
  /// coding FFmpeg's muxer uses. It ends with its own length, twelve bytes before the end of the file.
  /// </summary>
  private void _WriteIndex(MemoryStream output, List<long> syncpoints, List<long?[]> firstKeyPts, long maxPts, int maxStream) {
    var body = new MemoryStream();
    NutCodec.WriteV(body, (ulong)maxPts * (ulong)this._timeBases.Count + (ulong)this._timeBaseIds[maxStream]);
    NutCodec.WriteV(body, (ulong)syncpoints.Count);
    var previous = 0L;
    foreach (var position in syncpoints) {
      NutCodec.WriteV(body, (ulong)((position >> 4) - (previous >> 4)));
      previous = position;
    }

    var count = syncpoints.Count;
    for (var s = 0; s < this._streams.Length; ++s) {
      var keys = new long?[count];
      // Entry j is the first key frame between syncpoints j - 1 and j, so entry 0 is always empty and the key
      // frames after the last syncpoint are not indexed — the convention FFmpeg's muxer and demuxer share.
      // The coded deltas must be positive, so an entry that does not move past the one before it is left out.
      var highest = -1L;
      for (var j = 1; j < count; ++j)
        if (firstKeyPts[j - 1][s] is { } key && key > highest) {
          keys[j] = key;
          highest = key;
        }

      var last = -1L;
      for (var j = 0; j < count; ++j) {
        if (j != 0 && keys[j] != null && keys[j] == keys[j - 1])
          keys[j] = null;

        var flag = keys[j] != null ^ j + 1 == count;
        var n = 0;
        for (; j < count && keys[j] != null == flag; ++j)
          ++n;

        NutCodec.WriteV(body, (ulong)(1 + 2 * (flag ? 1 : 0) + 4 * n));
        for (var k = j - n; k <= j && k < count; ++k) {
          if (keys[k] is not { } key)
            continue;
          NutCodec.WriteV(body, (ulong)(key - last));
          last = key;
        }
      }
    }

    // index_ptr counts the whole packet: startcode, forward pointer, body, itself and the checksum.
    var forward = body.Length + 8 + 4;
    var total = 8 + NutCodec.LengthOfV((ulong)forward) + (forward > 4096 ? 4 : 0) + forward;
    Span<byte> pointer = stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(pointer, total);
    body.Write(pointer);
    _WritePacket(output, NutCodec.INDEX_STARTCODE, destination => body.WriteTo(destination));
  }

  private static void _WritePacket(MemoryStream output, ulong startcode, Action<MemoryStream> writeBody) {
    var body = new MemoryStream();
    writeBody(body);
    var bytes = body.ToArray();
    var start = output.Position;
    Span<byte> code = stackalloc byte[8];
    BinaryPrimitives.WriteUInt64BigEndian(code, startcode);
    output.Write(code);
    NutCodec.WriteV(output, (ulong)bytes.Length + 4);
    if (bytes.Length + 4 > 4096) {
      var header = output.GetBuffer().AsSpan((int)start, (int)(output.Position - start));
      _WriteUInt32BigEndian(output, NutCodec.Crc(header));
    }

    output.Write(bytes);
    _WriteUInt32BigEndian(output, NutCodec.Crc(bytes));
  }

  private static void _WriteUInt32BigEndian(Stream output, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    output.Write(bytes);
  }
}
