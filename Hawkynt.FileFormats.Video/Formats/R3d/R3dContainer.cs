using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.R3d;

/// <summary>A bounded R3D atom, including its unmodified body.</summary>
public sealed class R3dAtom {
  private readonly Func<long, int, ReadOnlyMemory<byte>> _read;

  internal R3dAtom(int segment, long offset, string tag, long length, Func<long, int, ReadOnlyMemory<byte>> read) {
    this.Segment = segment;
    this.Offset = offset;
    this.Tag = tag;
    this.BodyLength = length;
    this._read = read;
  }

  /// <summary>Zero-based segment ordinal.</summary>
  public int Segment { get; }
  /// <summary>Byte offset of the atom header within its segment.</summary>
  public long Offset { get; }
  /// <summary>Four-character atom identifier.</summary>
  public string Tag { get; }
  /// <summary>Body size in bytes, excluding the atom header.</summary>
  public long BodyLength { get; }
  /// <summary>Unmodified body; file-backed atoms read only when requested.</summary>
  public ReadOnlyMemory<byte> Body => this.BodyLength > Array.MaxLength
    ? throw new NotSupportedException($"R3D {this.Tag} atom exceeds the managed packet size limit.")
    : this._read(this.Offset + 8, (int)this.BodyLength);
}

/// <summary>RED1 and RED2 REDCODE RAW clips; coded frames are not decoded here.</summary>
/// <remarks>
/// RED1 packet layouts follow FFmpeg's LGPL-2.1-or-later libavformat/r3d.c; the RED2 atom, frame and
/// index layout follows telemetry-parser's MIT-licensed RED reader (see the accompanying
/// specification). A RED2 frame's coded bytes are carried opaque after its frame header and metadata.
/// </remarks>
// The explicit RED tag outranks elementary-stream start-code heuristics: an atom size can start 00 00 01.
[FormatDetectionPriority(-10)]
[FormatMimeType("video/x-red-r3d")]
public sealed class R3dContainer : IVideoContainerReader<R3dContainer> {

  private sealed record _Header(int Generation, int Clock, int Width, int Height, Rational Rate, int Channels, string Name);
  private sealed record _Segment(_Header Header, R3dAtom[] Atoms, R3dAtom[] Video, bool IndexValid, int SampleRate,
    TextMetadataEntry[] Metadata, ReadOnlyMemory<byte> HeaderAtom);

  /// <summary>The RED2 frame clock: frame timestamps count microseconds.</summary>
  internal const int Red2Clock = 1_000_000;

  /// <summary>RED2 atoms start on, and are padded to, 4 KiB blocks.</summary>
  internal const int Red2Block = 4096;

  /// <summary>A RED2 frame atom's fixed header before its metadata, excluding the atom header.</summary>
  internal const int Red2FrameHeader = 88;

  /// <summary>The largest header atom kept for remuxing; camera headers are a few KiB.</summary>
  private const int _MAXIMUM_HEADER = 16 << 20;

  internal const string Red2FrameTag = "RDI\u0001";
  internal const string Red2IndexTag = "RII\u0001";

  private readonly _Segment[] _segments;
  private readonly R3dAtom[] _video;
  private readonly MediaStreamInfo[] _streams;

  private R3dContainer(_Segment[] segments, string? sidecar) {
    this._segments = segments;
    this.SidecarPath = sidecar;
    var header = segments[0].Header;
    var sampleRate = 0;
    foreach (var segment in segments) {
      var h = segment.Header;
      if (h.Generation != header.Generation || h.Clock != header.Clock || h.Width != header.Width || h.Height != header.Height
          || h.Rate != header.Rate || h.Channels != header.Channels)
        throw new InvalidDataException("R3D clip parts disagree on stream geometry or timing.");
      if (segment.SampleRate == 0)
        continue;
      if (sampleRate != 0 && sampleRate != segment.SampleRate)
        throw new InvalidDataException("R3D clip parts disagree on audio sample rate.");
      sampleRate = segment.SampleRate;
    }

    this._video = segments.SelectMany(static s => s.Video).ToArray();
    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("REDV"),
        CodecId = "REDCODE RAW", Width = header.Width, Height = header.Height,
        TimeBase = new Rational(1, header.Clock), FrameRate = header.Rate,
        DeclaredFrameCount = this._video.LongLength, Name = header.Name,
        ContainerPrivateData = segments[0].HeaderAtom,
      },
    };
    if (header.Channels != 0)
      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("in32"),
        Handler = CodecTag.FromCharacters("REDA"), CodecId = "pcm_s32be",
        TimeBase = new Rational(1, header.Clock), Channels = header.Channels,
        SampleRate = sampleRate, BitsPerSample = 32,
      });
    this._streams = streams.ToArray();
  }

  /// <summary>All atoms, including unknown metadata, in segment and file order.</summary>
  public IEnumerable<R3dAtom> Atoms => this._segments.SelectMany(static s => s.Atoms);

  /// <summary>The header generation: 1 for RED1 (RED ONE), 2 for RED2 (later cameras).</summary>
  public int Generation => this._segments[0].Header.Generation;

  /// <summary>True when each part carries a valid on-disk video offset index.</summary>
  public bool HasValidVideoIndex => this._segments.All(static s => s.IndexValid);

  /// <summary>Existing clip-level RMD sidecar path, if discovered during file opening.</summary>
  public string? SidecarPath { get; }

  public static string PrimaryExtension => ".r3d";
  public static string[] FileExtensions => [".r3d", ".rdc"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && _U32(header) >= 8
       && (header.Slice(4, 4).SequenceEqual("RED1"u8) || header.Slice(4, 4).SequenceEqual("RED2"u8))
      ? true : null;

  public static R3dContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static R3dContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new([_Parse(data.LongLength, 0, (at, count) => data.AsMemory((int)at, count), (at, count) => data.AsMemory((int)at, count))], null);
  }

  /// <summary>Opens the contiguous numbered R3D files of a clip, and discovers its RMD sidecar.</summary>
  public static R3dContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("R3D file not found.", file.FullName);
    var stem = Path.GetFileNameWithoutExtension(file.Name);
    var numbered = _Part(stem, out var clip, out _);
    var parts = new SortedDictionary<int, FileInfo>();
    string? sidecar = null;
    foreach (var sibling in file.Directory!.EnumerateFiles()) {
      var name = Path.GetFileNameWithoutExtension(sibling.Name);
      if (sibling.Extension.Equals(".rmd", StringComparison.OrdinalIgnoreCase)
          && name.Equals(clip, StringComparison.OrdinalIgnoreCase))
        sidecar = sibling.FullName;
      if (!numbered || !sibling.Extension.Equals(".r3d", StringComparison.OrdinalIgnoreCase)
          || !_Part(name, out var other, out var number)
          || !other.Equals(clip, StringComparison.OrdinalIgnoreCase))
        continue;
      if (!parts.TryAdd(number, sibling))
        throw new InvalidDataException("R3D clip contains duplicate part numbers.");
    }
    if (!numbered || parts.Count == 0)
      return new([_ParseFile(file.FullName, 0)], sidecar);

    var segments = new List<_Segment>();
    foreach (var (number, part) in parts) {
      if (number != segments.Count + 1)
        throw new InvalidDataException("R3D clip has missing numbered parts.");
      segments.Add(_ParseFile(part.FullName, segments.Count));
    }
    return new(segments.ToArray(), sidecar);
  }

  private static bool _Part(string stem, out string clip, out int number) {
    clip = stem;
    number = 0;
    if (stem.Length < 5 || stem[^4] != '_')
      return false;
    foreach (var digit in stem.AsSpan(stem.Length - 3))
      if (digit is < '0' or > '9')
        return false;
    if (!int.TryParse(stem.AsSpan(stem.Length - 3), out number) || number == 0)
      return false;
    clip = stem[..^4];
    return true;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(R3dContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(R3dContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    if (container.Generation == 2)
      return container._video.Select(container._Packet);
    return _Red1Packets(container);
  }

  private static IEnumerable<CodedPacket> _Red1Packets(R3dContainer container) {
    foreach (var atom in container.Atoms)
      if (atom.Tag is "REDV" or "REDA")
        yield return container._Packet(atom);
  }

  public static IEnumerable<CodedPacket> ReadPackets(R3dContainer container, int streamIndex)
    => streamIndex switch {
      0 => container._video.Select(container._Packet),
      1 when container.Generation == 1 => container.Atoms.Where(static a => a.Tag == "REDA").Select(container._Packet),
      _ => [],
    };

  /// <summary>Reads an independent frame by zero-based clip ordinal without walking earlier packets.</summary>
  public CodedPacket ReadVideoFrame(int index) {
    if ((uint)index >= (uint)this._video.Length)
      throw new ArgumentOutOfRangeException(nameof(index));
    return this._Packet(this._video[index]);
  }

  public static VideoMetadata Metadata(R3dContainer container) => new() {
    Streams = container._streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
    TextEntries = container._segments[0].Metadata,
    Duration = container._streams[0].FrameRate.IsKnown
      ? new Rational(container._streams[0].FrameRate.Denominator, container._streams[0].FrameRate.Numerator).Scale(container._video.LongLength)
      : null,
  };

  private CodedPacket _Packet(R3dAtom atom) {
    var body = atom.Body;
    var clock = this._segments[0].Header.Clock;
    if (atom.Tag == Red2FrameTag) {
      var prefix = _Red2Prefix(body.Span);
      var stamp = _Red2Timestamp(body.Span);
      var rate = this._streams[0].FrameRate;
      long? duration = rate.IsKnown ? clock * rate.Denominator / rate.Numerator : null;
      return new(0, body[prefix..], stamp, stamp, duration, true, ContainerPrivateData: body[..prefix]);
    }

    var timestamp = _U32(body.Span);
    if (atom.Tag == "REDV") {
      var prefix = _VideoPrefix(body.Span);
      var rate = this._streams[0].FrameRate;
      long? duration = rate.IsKnown ? clock * rate.Denominator / rate.Numerator : null;
      return new(0, body[prefix..], timestamp, timestamp, duration, true, ContainerPrivateData: body[..prefix]);
    }

    var samples = _U32(body.Span[8..]);
    var sampleRate = _U32(body.Span[4..]);
    var ticks = (long)(((ulong)samples * (uint)clock + sampleRate / 2) / sampleRate);
    return new(1, body[24..], timestamp, timestamp, samples == 0 ? null : ticks, true, ContainerPrivateData: body[..24]);
  }

  private static _Segment _ParseFile(string path, int segment) {
    using var stream = File.OpenRead(path);
    var length = stream.Length;
    ReadOnlyMemory<byte> Scan(long at, int count) => _Read(stream, at, count);
    ReadOnlyMemory<byte> Load(long at, int count) {
      using var file = File.OpenRead(path);
      if (file.Length != length)
        throw new InvalidDataException("R3D clip part changed size after opening.");
      return _Read(file, at, count);
    }

    return _Parse(length, segment, Scan, Load);
  }

  private static ReadOnlyMemory<byte> _Read(Stream stream, long at, int count) {
    var bytes = new byte[count];
    stream.Position = at;
    stream.ReadExactly(bytes);
    return bytes;
  }

  private static _Segment _Parse(long length, int segment,
    Func<long, int, ReadOnlyMemory<byte>> scan, Func<long, int, ReadOnlyMemory<byte>> load) {
    if (length < 8)
      throw new InvalidDataException("Truncated R3D atom header.");
    var signature = scan(0, 8).Span;
    if (signature[4..].SequenceEqual("RED2"u8))
      return _ParseRed2(length, segment, scan, load);
    if (!signature[4..].SequenceEqual("RED1"u8))
      throw new InvalidDataException("R3D requires a leading RED1 header.");

    var atoms = new List<R3dAtom>();
    var video = new List<R3dAtom>();
    for (long at = 0; at < length;) {
      if (length - at < 8)
        throw new InvalidDataException("Truncated R3D atom header.");
      var head = scan(at, 8).Span;
      var size = _U32(head);
      var tag = Encoding.ASCII.GetString(head.Slice(4, 4));
      // A recording cut inside a media atom keeps the complete packets before the cut, as FFmpeg
      // returns them; the partial atom itself is dropped.
      if (size >= 8 && size > length - at && video.Count > 0 && tag is "REDV" or "REDA")
        break;
      if (size < 8 || size > length - at)
        throw new InvalidDataException($"Invalid R3D atom size {size} at {at}.");
      var atom = new R3dAtom(segment, at, tag, size - 8L, load);
      atoms.Add(atom);
      if (tag == "REDV")
        video.Add(atom);
      at += size;
    }

    if (atoms[0].BodyLength < 316)
      throw new InvalidDataException("Truncated R3D RED1 header.");
    if (atoms[0].BodyLength > _MAXIMUM_HEADER)
      throw new InvalidDataException("R3D RED1 header atom is implausibly large.");
    var header = _ReadHeader(scan(8, 316).Span);
    var sampleRate = 0;
    foreach (var atom in atoms) {
      if (atom.Tag == "REDV") {
        if (atom.BodyLength < 12)
          throw new InvalidDataException("Truncated R3D REDV prefix.");
        var prefix = _U16(scan(atom.Offset + 8, 12).Span[10..]) > 4 ? 28 : 12;
        if (atom.BodyLength <= prefix)
          throw new InvalidDataException("Truncated or empty R3D REDV packet.");
        continue;
      }
      if (atom.Tag != "REDA")
        continue;
      if (header.Channels == 0 || atom.BodyLength < 24)
        throw new InvalidDataException("R3D REDA has no declared channels or is truncated.");
      var rate = _Positive(_U32(scan(atom.Offset + 12, 4).Span), "audio sample rate");
      if (sampleRate != 0 && sampleRate != rate)
        throw new InvalidDataException("R3D REDA changes the audio sample rate.");
      sampleRate = rate;
      // Camera audio atoms can end in alignment padding shorter than one sample frame; FFmpeg
      // keeps everything after the 24-byte prefix as the packet, and so does this reader.
    }
    return new(header, atoms.ToArray(), video.ToArray(), _ValidIndex(atoms, video, scan), sampleRate,
      atoms.Count > 1 ? _ReadClipMetadata(atoms[1], scan) : [], scan(0, (int)(atoms[0].BodyLength + 8)));
  }

  // RED2: a header atom, then atoms each starting on a 4 KiB block (frames RDI\x01, data RDX\x01/02,
  // audio, indexes RII/RIA/RIX), then a footer (REOB, REOF or REOC) in the part's last 4 KiB. Offsets
  // into the header are relative to the atom, header included, as telemetry-parser documents them.
  private static _Segment _ParseRed2(long length, int segment,
    Func<long, int, ReadOnlyMemory<byte>> scan, Func<long, int, ReadOnlyMemory<byte>> load) {
    var headerSize = _U32(scan(0, 8).Span);
    if (headerSize < 0x44 + 24 || headerSize > length || headerSize > _MAXIMUM_HEADER)
      throw new InvalidDataException($"Invalid R3D RED2 header size {headerSize}.");
    var headerAtom = scan(0, (int)headerSize);
    var header = _ReadRed2Header(headerAtom.Span);

    var atoms = new List<R3dAtom> { new(segment, 0, "RED2", headerSize - 8L, load) };
    var video = new List<R3dAtom>();
    for (var at = _RoundUp(headerSize, Red2Block); at < length;) {
      if (length - at < 8)
        throw new InvalidDataException("Truncated R3D atom header.");
      var head = scan(at, 8).Span;
      var size = _U32(head);
      var tag = Encoding.ASCII.GetString(head.Slice(4, 4));
      // Zeros pad the part after its footer up to the next block; nothing follows them.
      if (size == 0 && atoms[^1].Tag is "REOB" or "REOF" or "REOC")
        break;
      if (size >= 8 && size > length - at && video.Count > 0 && tag == Red2FrameTag)
        break;
      if (size < 8 || size > length - at)
        throw new InvalidDataException($"Invalid R3D atom size {size} at {at}.");
      var atom = new R3dAtom(segment, at, tag, size - 8L, load);
      atoms.Add(atom);
      if (tag == Red2FrameTag) {
        if (atom.BodyLength < Red2FrameHeader)
          throw new InvalidDataException("Truncated R3D RED2 frame header.");
        var metadata = _U16(scan(at + 8 + 86, 2).Span);
        if (atom.BodyLength <= Red2FrameHeader + metadata)
          throw new InvalidDataException("Truncated or empty R3D RED2 frame.");
        video.Add(atom);
      }
      at += _RoundUp(size, Red2Block);
    }

    if (video.Count == 0)
      throw new InvalidDataException("R3D RED2 part holds no complete frame.");
    return new(header, atoms.ToArray(), video.ToArray(), _ValidRed2Index(length, atoms, video, scan), 0,
      _Red2Metadata(headerAtom.Span), headerAtom);
  }

  private static _Header _ReadRed2Header(ReadOnlySpan<byte> atom) {
    if (atom[0x40] == 0 || !atom.Slice(0x44, 3).SequenceEqual("rdi"u8))
      throw new InvalidDataException("R3D RED2 header declares no video stream descriptor.");
    var descriptor = atom.Slice(0x44, 24);
    var width = _Positive(_U32(descriptor[8..]), "width");
    var height = _Positive(_U32(descriptor[12..]), "height");
    var denominator = _U16(descriptor[18..]);
    var numerator = _U32(descriptor[20..]);
    var rate = numerator is 0 or > int.MaxValue || denominator == 0 ? Rational.Unknown : new((int)numerator, denominator);
    return new(2, Red2Clock, width, height, rate, 0, string.Empty);
  }

  /// <summary>The bounds of a RED2 header's clip metadata block: after the stream descriptors.</summary>
  internal static bool TryLocateRed2Metadata(ReadOnlySpan<byte> atom, out int start, out int size) {
    start = size = 0;
    if (atom.Length < 0x44)
      return false;
    var at = 0x44;
    ReadOnlySpan<int> lengths = [24, 20, 16];
    for (var kind = 0; kind < 3; ++kind) {
      var tag = kind switch { 0 => "rdi"u8, 1 => "rda"u8, _ => "rdx"u8 };
      for (var n = 0; n < atom[0x40 + kind]; ++n) {
        if (atom.Length - at < lengths[kind] || !atom.Slice(at, 3).SequenceEqual(tag))
          return false;
        at += lengths[kind];
      }
    }
    if (atom.Length - at < 2)
      return false;
    size = _U16(atom[at..]);
    start = at + 2;
    return size <= atom.Length - start;
  }

  private static TextMetadataEntry[] _Red2Metadata(ReadOnlySpan<byte> atom) {
    if (!TryLocateRed2Metadata(atom, out var start, out var size))
      return [];
    var entries = new List<TextMetadataEntry>(_ParseDirectory(atom.Slice(start, size)));
    // The audio and data streams are kept as atoms; their payload layout is not established.
    if (atom[0x41] != 0)
      entries.Add(new("red2_audio_streams", atom[0x41].ToString(System.Globalization.CultureInfo.InvariantCulture)));
    return entries.ToArray();
  }

  // The footer sits in the part's last 4 KiB: the file size (u64 at 0x40), the stream counts (bytes at
  // 0x4C) and from 0x50 a 24-byte descriptor per video stream naming its index atom's block and frame
  // count. The index (RII) has at 0x40 how many u32s follow an entry's block, then one entry per frame.
  private static bool _ValidRed2Index(long length, List<R3dAtom> atoms, List<R3dAtom> video,
    Func<long, int, ReadOnlyMemory<byte>> scan) {
    var footer = atoms[^1];
    if (footer.Tag is not ("REOB" or "REOF" or "REOC") || footer.Offset != length - Red2Block
        || footer.BodyLength < 0x50 + 24 - 8 || footer.BodyLength > Red2Block - 8)
      return false;
    var body = scan(footer.Offset, (int)footer.BodyLength + 8).Span;
    if (BinaryPrimitives.ReadUInt64BigEndian(body[0x40..]) != (ulong)length || body[0x4C] == 0
        || !body.Slice(0x50, 4).SequenceEqual("rdi\u0001"u8))
      return false;
    var block = _U32(body[0x54..]);
    var count = _U32(body[0x5C..]);
    var index = atoms.Find(a => a.Offset == (long)block * Red2Block && a.Tag == Red2IndexTag);
    if (index == null || count != video.Count || index.BodyLength < 0x44 - 8)
      return false;
    var width = 4 * (1 + scan(index.Offset + 0x40, 1).Span[0]);
    if (index.BodyLength + 8 != 0x44 + (long)count * width)
      return false;
    const int entriesPerBlock = 1024;
    for (var first = 0; first < video.Count;) {
      var take = Math.Min(entriesPerBlock, video.Count - first);
      var entries = scan(index.Offset + 0x44 + (long)width * first, take * width).Span;
      for (var i = 0; i < take; ++i) {
        var entry = entries.Slice(i * width, width);
        var frame = video[first + i];
        if ((long)_U32(entry) * Red2Block != frame.Offset || _U32(entry[^4..]) != frame.BodyLength + 8)
          return false;
      }
      first += take;
    }
    return true;
  }

  private static long _RoundUp(long value, int block) => (value + block - 1) / block * block;

  private static int _Red2Prefix(ReadOnlySpan<byte> body) {
    if (body.Length < Red2FrameHeader)
      throw new InvalidDataException("Truncated R3D RED2 frame header.");
    var prefix = Red2FrameHeader + _U16(body[86..]);
    if (body.Length <= prefix)
      throw new InvalidDataException("Truncated or empty R3D RED2 frame.");
    return prefix;
  }

  private static long _Red2Timestamp(ReadOnlySpan<byte> body) {
    var value = BinaryPrimitives.ReadUInt64BigEndian(body[56..]);
    return value <= long.MaxValue ? (long)value : throw new InvalidDataException("R3D RED2 frame timestamp is out of range.");
  }

  // The documented RED1 directory is in the first post-header atom, at offset 0x22
  // including its atom header. Do not search arbitrary image data for apparent metadata.
  private static TextMetadataEntry[] _ReadClipMetadata(R3dAtom atom, Func<long, int, ReadOnlyMemory<byte>> scan) {
    const int directoryOffset = 0x22;
    const int bodyPrefix = directoryOffset - 8 + 2;
    if (atom.BodyLength < bodyPrefix)
      return [];
    var size = _U16(scan(atom.Offset + directoryOffset, 2).Span);
    if (size == 0 || size > atom.BodyLength - bodyPrefix)
      return [];
    return _ParseDirectory(scan(atom.Offset + directoryOffset + 2, size).Span);
  }

  // Entries: u16 total length including the four-byte prefix, u16 tag, value. Shared by the RED1
  // directory and the RED2 header's clip metadata block, which use the same entry form and tags.
  private static TextMetadataEntry[] _ParseDirectory(ReadOnlySpan<byte> directory) {
    var entries = new List<TextMetadataEntry>();
    for (var at = 0; at < directory.Length;) {
      var tail = directory[at..];
      if (tail.Length < 4)
        return [];
      var count = _U16(tail);
      if (count < 4 || count > tail.Length)
        return [];
      var key = _U16(tail[2..]) switch {
        0x1000 or 0x10ad => "start_edgecode",
        0x1001 or 0x10ae => "start_timecode",
        0x1029 => "reel_timecode",
        0x101a => "reel",
        0x101b => "take",
        0x1019 => "camera_type",
        0x1006 => "serial_number",
        0x1025 => "firmware_version",
        _ => null,
      };
      if (key != null) {
        var value = tail.Slice(4, count - 4);
        var end = value.IndexOf((byte)0);
        if (end >= 0)
          value = value[..end];
        var text = Encoding.UTF8.GetString(value);
        if (text.Length != 0)
          entries.Add(new(key, text));
      }
      at += count;
    }
    return entries.ToArray();
  }

  private static _Header _ReadHeader(ReadOnlySpan<byte> body) {
    if (body.Length < 316)
      throw new InvalidDataException("Truncated R3D RED1 header.");
    var clock = _Positive(_U32(body[4..]), "clock");
    var width = _Positive(_U32(body[44..]), "width");
    var height = _Positive(_U32(body[48..]), "height");
    var numerator = _U16(body[54..]);
    var denominator = _U16(body[56..]);
    var name = body.Slice(59, 257);
    var end = name.IndexOf((byte)0);
    return new(1, clock, width, height,
      numerator == 0 || denominator == 0 ? Rational.Unknown : new(numerator, denominator),
      body[58], Encoding.UTF8.GetString(end < 0 ? name : name[..end]));
  }

  private static int _VideoPrefix(ReadOnlySpan<byte> body) {
    if (body.Length < 12)
      throw new InvalidDataException("Truncated R3D REDV prefix.");
    var prefix = _U16(body[10..]) > 4 ? 28 : 12;
    if (body.Length <= prefix)
      throw new InvalidDataException("Truncated or empty R3D REDV packet.");
    return prefix;
  }

  private static bool _ValidIndex(List<R3dAtom> atoms, List<R3dAtom> video,
    Func<long, int, ReadOnlyMemory<byte>> scan) {
    var footer = atoms[^1];
    if (footer.Tag is not ("REOB" or "REOF" or "REOS") || footer.BodyLength != 48)
      return false;
    var offset = _U32(scan(footer.Offset + 8, 4).Span);
    var index = atoms.Find(a => a.Offset == offset && a.Tag == "RDVO");
    if (index == null || index.BodyLength % 4 != 0 || index.BodyLength / 4 < video.Count)
      return false;
    // Read only the entries that could describe actual frames, plus the optional terminator.
    // Padding after a zero is not part of the index. Never allocate from the declared size.
    const int entriesPerBlock = 1024;
    for (var first = 0; first < video.Count;) {
      var count = Math.Min(entriesPerBlock, video.Count - first);
      var entries = scan(index.Offset + 8 + 4L * first, count * 4).Span;
      for (var i = 0; i < count; ++i)
        if (_U32(entries[(4 * i)..]) != video[first + i].Offset)
          return false;
      first += count;
    }

    return index.BodyLength == 4L * video.Count
      || _U32(scan(index.Offset + 8 + 4L * video.Count, 4).Span) == 0;
  }

  private static int _Positive(uint value, string field)
    => value is > 0 and <= int.MaxValue ? (int)value : throw new InvalidDataException($"Invalid R3D {field}: {value}.");

  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
  private static ushort _U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data);
}
