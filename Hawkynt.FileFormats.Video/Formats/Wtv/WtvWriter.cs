using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using static FileFormat.Wtv.WtvContainer;
using static FileFormat.Wtv.WtvFileSystem;

namespace FileFormat.Wtv;

/// <summary>Writes clear SBE streams and their WTV virtual filesystem.</summary>
// No VerifiedBy claim until an external reader has successfully validated the output.
public sealed class WtvWriter : IVideoContainerWriter<WtvWriter> {

  private static readonly Guid _STREAM1 = new("c2d2c3a1-9a7e-11da-8bf7-0007e95ead8d");
  private static readonly Guid _INDEX = new("c2d2c396-9a7e-11da-8bf7-0007e95ead8d");
  private static readonly Guid _SYNC = new("c2d2c397-9a7e-11da-8bf7-0007e95ead8d");
  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly MemoryStream _timeline = new();
  private readonly List<(Guid Id, long Position, uint Stream, long Serial)> _headers = [];
  private readonly List<(long Serial, long Position)> _events = [];
  private readonly List<(long Timestamp, long Serial)> _times = [];
  private long _serial = 1;
  private long _previous = -1;
  private long _firstIndex = -1;
  private long _lastTimestamp = -1;
  private long _maxPts;
  private long _maxSerial;
  private bool _finished;
  private bool _headersWritten;
  private readonly List<CodedPacket> _pending = [];
  private int _pendingBytes;

  private WtvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is 0 or > 32766)
      throw new NotSupportedException("WTV requires one or more streams within its 15-bit stream id range.");
    this._streams = streams.ToArray();
    this._metadata = metadata;

    for (var i = 0; i < this._streams.Length; ++i) {
      var stream = this._streams[i];
      if (stream.Index != i)
        throw new ArgumentException("WTV stream indexes must be dense and zero-based.", nameof(streams));
      if (!stream.TimeBase.IsKnown || stream.TimeBase.Numerator <= 0 || stream.TimeBase.Denominator <= 0)
        throw new NotSupportedException($"WTV stream {i} requires a positive time base.");
      if (!_NeedsConfiguration(stream))
        _ = _MediaType(stream);
    }

    if (!this._streams.Any(_NeedsConfiguration))
      this._WriteHeaders();
  }

  private void _WriteHeaders() {
    this._headersWritten = true;
    for (var i = 0; i < this._streams.Length; ++i) {
      var stream = this._streams[i];
      this._HeaderChunk(_STREAM1, 0x80000001, w => {
        w.Write(1);
        w.Write(0L);
        w.Write(_MediaType(stream));
      });
      if (i == 0)
        this._WriteSync();
    }

    foreach (var stream in this._streams)
      this._HeaderChunk(StreamDescription, 0x80000000U | (uint)(stream.Index + 2), w => {
        w.Write(1);
        w.Write(stream.Index + 2);
        w.Write(1);
        w.Write(0L);
        w.Write(_MediaType(stream));
      });

    if (this._headers.Count != 0)
      this._WriteIndex();
  }

  public static string PrimaryExtension => ".wtv";
  public static string[] FileExtensions => [".wtv"];
  public static WtvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("WTV writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new InvalidDataException("WTV packet names an undeclared stream.");
    if (packet.Data.IsEmpty)
      throw new NotSupportedException("WTV does not represent empty coded packets.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("WTV cannot represent this packet's container-private framing.");

    if (!this._headersWritten) {
      var index = packet.StreamIndex;
      var stream = this._streams[index];
      if (_NeedsConfiguration(stream) && _TryConfigure(stream, packet.Data.Span) is { } configured)
        this._streams[index] = configured;
      if (this._pending.Count >= 4096 || packet.Data.Length > 16 * 1024 * 1024 - this._pendingBytes)
        throw new InvalidDataException("WTV could not determine stream geometry within its bounded header lookahead.");
      this._pending.Add(packet with { Data = packet.Data.ToArray() });
      this._pendingBytes += packet.Data.Length;
      if (this._streams.Any(_NeedsConfiguration))
        return;
      this._WriteHeaders();
      foreach (var buffered in this._pending)
        this._WritePacket(buffered);
      this._pending.Clear();
      this._pendingBytes = 0;
      return;
    }
    this._WritePacket(packet);
  }

  private void _WritePacket(CodedPacket packet) {
    var stream = this._streams[packet.StreamIndex];
    var pts = packet.PresentationTimestamp is { } time
      ? ContainerWriterTools.Rescale(time, stream.TimeBase, 10000000)
      : -1;
    if (packet.PresentationTimestamp != null && pts == -1)
      throw new NotSupportedException("WTV reserves timestamp -1 for absent PTS.");
    if (this._events.Count == 0 || this._serial - this._events[^1].Serial >= 50)
      this._WriteSync();
    if (pts >= 0 && (this._times.Count == 0 || (Int128)pts - this._times[^1].Timestamp >= 5000000))
      this._times.Add((pts, this._serial));
    if (pts >= this._maxPts) {
      this._maxPts = pts;
      this._maxSerial = this._serial;
    }

    var sid = (uint)(packet.StreamIndex + 2);
    var timestamp = new byte[56];
    BinaryPrimitives.WriteInt64LittleEndian(timestamp.AsSpan(8), pts);
    BinaryPrimitives.WriteInt64LittleEndian(timestamp.AsSpan(16), pts);
    BinaryPrimitives.WriteInt64LittleEndian(timestamp.AsSpan(24), pts == -1 ? 0 : pts);
    BinaryPrimitives.WriteInt64LittleEndian(timestamp.AsSpan(40), stream.Kind == MediaStreamKind.Video && packet.IsKeyFrame ? 1 : 0);
    this._lastTimestamp = this._WriteChunk(Timestamp, sid | 0x40000000, timestamp);
    this._WriteChunk(Packet, sid, packet.Data.Span);
    ++this._serial;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("WTV writer has already been finished.");
    if (!this._headersWritten)
      throw new InvalidDataException("WTV stream configuration was not found before end of input.");
    this._finished = true;

    using var file = new MemoryStream();
    using var writer = new BinaryWriter(file, Encoding.Unicode, leaveOpen: true);
    writer.Write(Signature.ToByteArray());
    writer.Write(new Guid("c2d2c38c-9a7e-11da-8bf7-0007e95ead8d").ToByteArray());
    writer.Write(1);
    writer.Write(2);
    writer.Write(SectorSize);
    writer.Write(262144);
    _Pad(file, SectorSize);

    var timeline = _Store(file, this._timeline.ToArray());
    var events = _Store(file, _Build(w => {
      foreach (var (serial, position) in this._events) { w.Write(serial); w.Write(position); }
    }));
    var offsets = new List<long>();
    var attributes = _Store(file, this._Attributes(offsets));
    var redirector = _Store(file, _Build(w => {
      foreach (var offset in offsets) w.Write(offset);
    }));
    var times = _Store(file, _Build(w => {
      foreach (var (timestamp, serial) in this._times) { w.Write(timestamp); w.Write(serial); }
      w.Write(this._maxPts);
      w.Write(this._maxSerial);
    }));

    var rootSector = (uint)(file.Position / SectorSize);
    var root = _Build(w => {
      _Directory(w, "timeline.table.0.header.Events", default, _Build(h => { h.Write(16); h.Write(new byte[84]); h.Write(50L); }));
      _Directory(w, "timeline.table.0.entries.Events", events);
      _Directory(w, "timeline", timeline);
      _Directory(w, "table.0.header.legacy_attrib", default, _Build(h => {
        h.Write(-1); h.Write(new byte[12]);
        var name = _String("legacy_attrib");
        h.Write(name); h.Write(new byte[(8 - name.Length % 8) % 8 + 32]);
      }));
      _Directory(w, "table.0.entries.legacy_attrib", attributes);
      _Directory(w, "table.0.redirector.legacy_attrib", redirector);
      _Directory(w, "table.0.header.time", default, _Build(h => { h.Write(16); h.Write(new byte[76]); h.Write(64L); }));
      _Directory(w, "table.0.entries.time", times);
    });
    if (root.Length > SectorSize)
      throw new InvalidOperationException("WTV root exceeds one sector.");
    writer.Write(root);
    _Pad(file, SectorSize);
    var endSector = (uint)(file.Length / SectorSize);
    file.Position = 48;
    writer.Write(root.Length);
    writer.Write(0);
    writer.Write(rootSector);
    file.Position = 92;
    writer.Write(endSector);
    return file.ToArray();
  }

  // MPEG-TS declares stream types but not the geometry present in the coded headers.
  private static bool _NeedsConfiguration(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && _Is(stream, "MPG2") && stream.Handler.Value == 2
       && (stream.Width <= 0 || stream.Height <= 0)
       || stream.Kind == MediaStreamKind.Audio && (
         stream.Codec.Value is 3 or 4 && stream.Handler.Value == stream.Codec.Value
         || _Is(stream, "ac-3", "AC3 ") && stream.Handler.Value is 6 or 0x81
         && (stream.SampleRate <= 0 || stream.Channels <= 0));

  private static MediaStreamInfo? _TryConfigure(MediaStreamInfo stream, ReadOnlySpan<byte> data) {
    if (stream.Kind == MediaStreamKind.Video) {
      for (var i = 0; i <= data.Length - 8; ++i) {
        if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1 || data[i + 3] != 0xB3)
          continue;
        var width = (data[i + 4] << 4) | (data[i + 5] >> 4);
        var height = ((data[i + 5] & 15) << 8) | data[i + 6];
        var frameRate = (data[i + 7] & 15) switch {
          1 => new Rational(24000, 1001), 2 => new Rational(24, 1),
          3 => new Rational(25, 1), 4 => new Rational(30000, 1001),
          5 => new Rational(30, 1), 6 => new Rational(50, 1),
          7 => new Rational(60000, 1001), 8 => new Rational(60, 1),
          _ => Rational.Unknown,
        };
        if (width == 0 || height == 0 || !frameRate.IsKnown)
          throw new InvalidDataException("Invalid MPEG-2 sequence geometry or frame rate.");
        return new() {
          Index = stream.Index, Kind = stream.Kind, Codec = stream.Codec,
          Handler = stream.Handler, TimeBase = stream.TimeBase, Width = width, Height = height,
          FrameRate = frameRate, Language = stream.Language, Name = stream.Name,
        };
      }
      return null;
    }

    var ac3 = _Is(stream, "ac-3", "AC3 ");
    if (!ac3) {
      for (var i = 0; i <= data.Length - 4; ++i) {
        if (data[i] != 0xFF || (data[i + 1] & 0xE0) != 0xE0)
          continue;
        var version = (data[i + 1] >> 3) & 3;
        var layer = (data[i + 1] >> 1) & 3;
        var rateCode = (data[i + 2] >> 2) & 3;
        if (version == 1 || rateCode == 3 || layer == 0 || (data[i + 2] >> 4) == 15)
          continue;
        if (layer != 2)
          throw new NotSupportedException("WTV MPEG-TS audio is not MPEG Layer II.");
        var rate = (rateCode switch { 0 => 44100, 1 => 48000, _ => 32000 }) >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        return _AudioInfo(stream, "mpga", "mp2", rate, data[i + 3] >> 6 == 3 ? 1 : 2);
      }
    } else {
      for (var i = 0; i <= data.Length - 7; ++i) {
        if (data[i] != 0x0B || data[i + 1] != 0x77)
          continue;
        var rateCode = data[i + 4] >> 6;
        var bsid = data[i + 5] >> 3;
        if (bsid > 10)
          throw new NotSupportedException("WTV MPEG-TS audio is not legacy AC-3.");
        if (rateCode == 3 || (data[i + 4] & 63) > 37)
          continue;
        var mode = data[i + 6] >> 5;
        var bit = 3;
        if ((mode & 1) != 0 && mode != 1) bit += 2;
        if ((mode & 4) != 0) bit += 2;
        if (mode == 2) bit += 2;
        // These conditional fields occupy at most four bits before lfeon.
        var lfe = (data[i + 6] >> (7 - bit)) & 1;
        var channels = mode switch { 0 => 2, 1 => 1, 2 => 2, 3 => 3, 4 => 3, 5 => 4, 6 => 4, _ => 5 };
        var rate = (rateCode switch { 0 => 48000, 1 => 44100, _ => 32000 }) >> Math.Max(0, bsid - 8);
        return _AudioInfo(stream, "ac-3", "ac3", rate, channels + lfe);
      }
    }
    return null;
  }

  private static MediaStreamInfo _AudioInfo(MediaStreamInfo stream, string tag, string id, int rate, int channels)
    => new() {
      Index = stream.Index, Kind = stream.Kind, Codec = CodecTag.FromCharacters(tag), CodecId = id,
      Handler = stream.Handler, TimeBase = stream.TimeBase, SampleRate = rate, Channels = channels,
      BitsPerSample = stream.BitsPerSample, Language = stream.Language, Name = stream.Name,
    };

  private static byte[] _MediaType(MediaStreamInfo stream) {
    Guid subtype, format, major;
    byte[] body;
    if (stream.Kind == MediaStreamKind.Video && _Is(stream, "MPG2")) {
      if (stream.Width <= 0 || stream.Height <= 0)
        throw new NotSupportedException("WTV MPEG-2 video requires positive dimensions.");
      major = Video; subtype = Mpeg2; format = Mpeg2Format;
      body = new byte[132];
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), stream.Width);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), stream.Height);
      if (stream.FrameRate.IsKnown && stream.FrameRate.Numerator > 0 && stream.FrameRate.Denominator > 0)
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(40), ContainerWriterTools.Rescale(1,
          new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator), 10000000));
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(56), stream.Width);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(60), stream.Height);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(72), 40);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(76), stream.Width);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(80), stream.Height);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(84), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(86), 24);
      BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(88), CodecTag.FromCharacters("MPG2").Value);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(120), -1);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(124), -1);
    } else if (stream.Kind == MediaStreamKind.Audio && (_Is(stream, "mpga", ".mp2", "MP2 ") && stream.CodecId is not ("mp1" or "mp3") || _Is(stream, "ac-3", "AC3 "))) {
      if (stream.SampleRate <= 0 || stream.Channels is <= 0 or > ushort.MaxValue)
        throw new NotSupportedException("WTV audio requires sample rate and channel count.");
      major = Audio;
      var ac3 = _Is(stream, "ac-3", "AC3 ");
      subtype = ac3 ? Ac3 : Mp2;
      format = WaveFormat;
      body = new byte[18];
      BinaryPrimitives.WriteUInt16LittleEndian(body, ac3 ? (ushort)0x2000 : (ushort)0x50);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)stream.Channels);
      BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), stream.SampleRate);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(14), (ushort)Math.Clamp(stream.BitsPerSample, 0, ushort.MaxValue));
    } else
      throw new NotSupportedException($"WTV muxing does not support stream {stream.Index}: {stream.CodecId ?? stream.Codec.ToString()}.");

    return _Build(w => {
      w.Write(major.ToByteArray());
      w.Write(ProcessedSubtype.ToByteArray());
      w.Write(new byte[12]);
      w.Write(ProcessedFormat.ToByteArray());
      w.Write(body.Length + 32);
      w.Write(body);
      w.Write(subtype.ToByteArray());
      w.Write(format.ToByteArray());
    });
  }

  private static bool _Is(MediaStreamInfo stream, params string[] tags)
    => tags.Any(tag => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters(tag)));

  private void _HeaderChunk(Guid id, uint sid, Action<BinaryWriter> payload) {
    var position = this._timeline.Position;
    var body = _Build(w => { w.Write(this._previous); payload(w); });
    this._headers.Add((id, position, sid & 0x3FFFFFFF, this._serial));
    this._WriteChunk(id, sid, body);
    ++this._serial;
    if (this._headers.Count == 10)
      this._WriteIndex();
  }

  private void _WriteIndex() {
    var body = _Build(w => {
      w.Write(this._previous); w.Write(0L);
      foreach (var (id, position, stream, serial) in this._headers) {
        w.Write(id.ToByteArray()); w.Write(position); w.Write(stream); w.Write(0); w.Write(serial);
      }
    });
    var pos = this._WriteChunk(_INDEX, 0x80000000, body);
    if (this._firstIndex < 0)
      this._firstIndex = pos;
    this._headers.Clear();
    ++this._serial;
  }

  private void _WriteSync() {
    var previous = this._previous;
    var pos = this._WriteChunk(_SYNC, 0, _Build(w => {
      w.Write(Math.Max(0, this._firstIndex)); w.Write(this._lastTimestamp); w.Write(0L);
    }));
    ++this._serial;
    this._events.Add((this._serial, pos));
    this._previous = previous;
  }

  private long _WriteChunk(Guid id, uint sid, ReadOnlySpan<byte> body) {
    var pos = this._timeline.Position;
    Span<byte> header = stackalloc byte[32];
    id.TryWriteBytes(header);
    BinaryPrimitives.WriteInt32LittleEndian(header[16..], checked(32 + body.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(header[20..], sid);
    BinaryPrimitives.WriteInt64LittleEndian(header[24..], this._serial);
    this._timeline.Write(header);
    this._timeline.Write(body);
    _Pad(this._timeline, 8);
    this._previous = pos;
    return pos;
  }

  private byte[] _Attributes(List<long> offsets) => _Build(w => {
    void Write(string key, int type, byte[] value) {
      if (key.Contains('\0'))
        throw new InvalidDataException("WTV metadata key contains NUL.");
      offsets.Add(w.BaseStream.Position);
      w.Write(MetadataGuid.ToByteArray()); w.Write(type); w.Write(value.Length);
      w.Write(_String(key)); w.Write(value);
    }
    if (this._metadata.Title is { } title)
      Write("Title", 1, _String(title));
    if (this._metadata.CreationTime is { } created)
      Write("WM/EncodingTime", 4, _Build(b => b.Write(created.UtcDateTime.ToFileTimeUtc())));
    foreach (var text in this._metadata.TextEntries) {
      if (text.Keyword == "Title" && this._metadata.Title != null || text.Keyword == "WM/EncodingTime" && this._metadata.CreationTime != null)
        continue;
      if (text.Keyword is "WM/MediaOriginalBroadcastDateTime" or "WM/EncodingTime"
          && DateTimeOffset.TryParse(text.Text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
          && date.UtcDateTime >= DateTime.FromFileTimeUtc(0))
        Write(text.Keyword, 4, _Build(b => b.Write(date.UtcDateTime.ToFileTimeUtc())));
      else
        Write(text.Keyword, 1, _String(text.Text));
    }
    foreach (var picture in this._metadata.CoverArt) {
      if (picture.MimeType != "image/jpeg")
        throw new NotSupportedException($"WTV thumbnail MIME type '{picture.MimeType}' is not supported.");
      Write("WM/Picture", 2, _Build(b => {
        b.Write(_String("image/jpeg")); b.Write((byte)16); b.Write(_String(picture.Description ?? ""));
        b.Write(picture.Data.Length); b.Write(picture.Data);
      }));
      Write("WM/MediaThumbType", 0, _Build(b => b.Write(2)));
    }
  });

  private static byte[] _String(string text) => Encoding.Unicode.GetBytes(text + "\0");

  private readonly record struct Allocation(ulong Length, uint Sector, uint Depth);

  private static Allocation _Store(MemoryStream file, byte[] data) {
    var first = (uint)(file.Position / SectorSize);
    var count = Math.Max(1, (int)((data.LongLength + SectorSize - 1) / SectorSize));
    file.Write(data);
    if (data.Length == 0)
      file.WriteByte(0);
    _Pad(file, SectorSize);
    uint depth = 0;
    var pointer = first;
    if (count > 1) {
      var tables = new List<uint>();
      for (var i = 0; i < count;) {
        tables.Add((uint)(file.Position / SectorSize));
        var table = new byte[SectorSize];
        for (var j = 0; j < SectorSize && i < count; j += 4, ++i)
          BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(j), first + (uint)i);
        file.Write(table);
      }
      pointer = tables[0];
      depth = 1;
      if (tables.Count > 1) {
        if (tables.Count > 1024)
          throw new NotSupportedException("WTV file exceeds the two-level allocation table capacity.");
        pointer = (uint)(file.Position / SectorSize);
        depth = 2;
        var table = new byte[SectorSize];
        for (var i = 0; i < tables.Count; ++i)
          BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 4), tables[i]);
        file.Write(table);
      }
    }
    return new((ulong)(uint)data.Length | (1UL << 63) | (1UL << 60), pointer, depth);
  }

  private static void _Directory(BinaryWriter w, string name, Allocation allocation, byte[]? inline = null) {
    var nameBytes = _String(name);
    var nameSize = (nameBytes.Length + 7) & ~7;
    w.Write(DirectoryEntry.ToByteArray());
    w.Write(checked((ushort)(40 + nameSize + (inline?.Length ?? 8))));
    w.Write(new byte[6]);
    w.Write(inline == null ? allocation.Length : (ulong)(uint)inline.Length | (1UL << 62) | (1UL << 60));
    w.Write(nameSize / 2);
    w.Write(0);
    w.Write(nameBytes);
    w.Write(new byte[nameSize - nameBytes.Length]);
    if (inline != null)
      w.Write(inline);
    else { w.Write(allocation.Sector); w.Write(allocation.Depth); }
  }

  private static byte[] _Build(Action<BinaryWriter> action) {
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
    action(writer);
    return stream.ToArray();
  }

  private static void _Pad(MemoryStream stream, int alignment) {
    var count = (int)((alignment - stream.Position % alignment) % alignment);
    if (count > 0)
      stream.Write(new byte[count]);
  }
}
