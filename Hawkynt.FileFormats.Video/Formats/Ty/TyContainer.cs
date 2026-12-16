using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs.Mpeg;
using FileFormat.MpegVideo;

namespace FileFormat.Ty;

/// <summary>TiVo Series 1/2 recording stream, containing MPEG-2 video and MPEG or AC-3 audio.</summary>
[FormatMimeType("video/x-tivo")]
[FormatDetectionPriority(90)]
public sealed class TyContainer : IVideoContainerReader<TyContainer> {

  private const int ChunkSize = 128 * 1024;
  private const int MaxUnitSize = 16 * 1024 * 1024;
  private const uint MasterMagic = 0xF5467ABD;
  private const byte Video = 0xE0;
  private const byte Audio = 0xC0;

  private readonly MediaStreamInfo[] _streams;
  private readonly Dictionary<int, int> _indices;
  private readonly bool _series2;
  private readonly bool _ac3;

  private readonly record struct Record(byte Type, byte Subtype, ReadOnlyMemory<byte> Payload, bool Extended);

  private TyContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var keys = new SortedSet<int>();
    var mpeg = false;
    var series1 = false;
    foreach (var chunk in _Chunks(data)) {
      if (chunk is null)
        continue;
      foreach (var record in chunk) {
        keys.Add(_Key(record));
        if (record.Type == Video) {
          series1 |= record.Subtype == 6;
          this._series2 |= record.Subtype == 0xB;
        } else if (record.Type == Audio) {
          this._ac3 |= record.Subtype == 9;
          mpeg |= record.Subtype is 3 or 4;
        }
      }
    }

    if (mpeg && this._ac3)
      throw new NotSupportedException("TY with mixed MP2 and AC-3 records has ambiguous continuation records.");
    if (series1)
      this._series2 = false;
    if (keys.Count == 0)
      throw new InvalidDataException("TY stream contains no complete record table.");

    this._indices = new();
    var streams = new List<MediaStreamInfo>();
    // Keep video before audio, followed by any data records.
    foreach (var key in keys.OrderBy(static key => key == Video ? -2 : key == Audio ? -1 : key)) {
      var index = streams.Count;
      this._indices.Add(key, index);
      var (kind, tag, name) = key switch {
        Video => (MediaStreamKind.Video, "MPG2", "MPEG-2 video"),
        Audio when this._ac3 => (MediaStreamKind.Audio, "ac-3", "AC-3"),
        Audio => (MediaStreamKind.Audio, ".mp2", "MPEG Layer II"),
        1 => (MediaStreamKind.Data, "cc  ", "TY closed captions (field 1)"),
        2 => (MediaStreamKind.Data, "xds ", "TY closed captions / XDS (field 2)"),
        _ => (MediaStreamKind.Data, "ty  ", $"TY record 0x{key:X4}"),
      };
      streams.Add(new() { Index = index, Kind = kind, Codec = CodecTag.FromCharacters(tag), CodecId = name, TimeBase = new(1, 90000) });
    }
    this._streams = [.. streams];
    if (this._indices.TryGetValue(Video, out var videoIndex)) {
      foreach (var packet in ReadPackets(this, videoIndex)) {
        if (_Sequence(packet.Data) is not { } sequence)
          continue;
        this._streams[videoIndex] = new() {
          Index = videoIndex, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
          CodecId = "MPEG-2 video", TimeBase = new(1, 90000), Width = sequence.Width, Height = sequence.Height,
          FrameRate = sequence.FrameRate,
        };
        break;
      }
    }
  }

  /// <summary>The original recording bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".ty";
  public static string[] FileExtensions => [".ty", ".ty+"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12
       && BinaryPrimitives.ReadUInt32BigEndian(header) == MasterMagic
       && BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 2
       && BinaryPrimitives.ReadUInt32BigEndian(header[8..]) == ChunkSize ? true : null;

  public static TyContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static TyContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < ChunkSize || MatchesSignature(data) != true)
      throw new InvalidDataException("Missing or truncated TiVo TY master chunk.");
    return new(data);
  }

  public static TyContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(TyContainer container) => container._streams;

  public static VideoMetadata Metadata(TyContainer container)
    => new() { Streams = container._streams.Select(static stream => new MediaStreamMetadata(stream.Index, stream.Kind, stream.Codec)).ToArray() };

  public static IEnumerable<CodedPacket> ReadPackets(TyContainer container, int streamIndex)
    => ReadPackets(container).Where(packet => packet.StreamIndex == streamIndex);

  public static IEnumerable<CodedPacket> ReadPackets(TyContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    using var video = new MemoryStream();
    using var audio = new MemoryStream();
    using var picture = new MemoryStream();
    var videoSubtype = -1;
    var audioSubtype = -1;
    long? videoPts = null, audioPts = null, picturePts = null;
    var hasPicture = false;
    var keyFrame = false;

    foreach (var chunk in _Chunks(container.Data)) {
      if (chunk is null) {
        video.SetLength(0);
        audio.SetLength(0);
        picture.SetLength(0);
        videoSubtype = audioSubtype = -1;
        videoPts = audioPts = picturePts = null;
        hasPicture = keyFrame = false;
        continue;
      }

      foreach (var record in chunk) {
        var key = _Key(record);
        if (key == Video) {
          if (record.Subtype != 2 && videoSubtype >= 0)
            foreach (var packet in _FinishVideo())
              yield return packet;
          if (record.Subtype != 2 || videoSubtype < 0)
            videoSubtype = record.Subtype;
          _Append(video, record.Payload);
        } else if (key == Audio) {
          if (record.Subtype != 2 && audioSubtype >= 0 && _FinishAudio() is { } packet)
            yield return packet;
          if (record.Subtype != 2 || audioSubtype < 0)
            audioSubtype = record.Subtype;
          _Append(audio, record.Payload);
        } else {
          yield return new(container._indices[key], record.Payload,
            ContainerPrivateData: new byte[] { record.Type, record.Subtype });
        }
      }
    }

    if (videoSubtype >= 0)
      foreach (var packet in _FinishVideo())
        yield return packet;
    if (picture.Length != 0)
      foreach (var packet in _Pictures())
        yield return packet;
    if (audioSubtype >= 0 && _FinishAudio() is { } lastAudio)
      yield return lastAudio;

    IEnumerable<CodedPacket> _FinishVideo() {
      var bytes = video.ToArray();
      video.SetLength(0);
      var subtype = videoSubtype;
      var offset = subtype is 2 or 8 or 0xC ? -1 : _FindPes(bytes, Video);
      if (offset >= 0) {
        if (bytes.Length - offset < 16)
          yield break;
        videoPts = _Pts(bytes.AsSpan(offset + 9, 5));
        bytes = bytes[(offset + 16)..];
      }
      if (subtype == 6)
        yield break;
      if (subtype == 0xC && bytes.Length >= 6)
        bytes[5] |= 8;

      // Sequence/GOP headers belong to the following picture, not the previous one.
      var startsPicture = subtype is 8 or 0xA or 0xB;
      if (hasPicture && (startsPicture || subtype is 7 or 0xC))
        foreach (var packet in _Pictures())
          yield return packet;
      if (bytes.Length == 0)
        yield break;
      picturePts ??= videoPts;
      videoPts = null;
      keyFrame |= subtype == 8 || bytes.AsSpan().IndexOf(new byte[] { 0, 0, 1, 0xB3 }) >= 0;
      hasPicture |= startsPicture || MpegVideoReader.StartCodes(bytes).Any(static code => code.Code == 0);
      _Append(picture, bytes);
    }

    IEnumerable<CodedPacket> _Pictures() {
      var bytes = picture.ToArray();
      var pts = picturePts;
      var initialKey = keyFrame;
      picture.SetLength(0);
      picturePts = null;
      hasPicture = keyFrame = false;

      // A TY record is not necessarily a picture. Preserve all elementary bytes, including
      // sequence end codes, and cut any additional pictures at their own headers.
      var start = 0;
      var nextHeader = -1;
      var sawPicture = false;
      var first = true;
      foreach (var (position, code) in MpegVideoReader.StartCodes(bytes)) {
        if (code == 0) {
          if (sawPicture) {
            var end = nextHeader >= 0 ? nextHeader : position;
            yield return _VideoPacket(bytes.AsMemory(start, end - start), first ? pts : null, first && initialKey);
            first = false;
            start = end;
          }
          sawPicture = true;
          nextHeader = -1;
        } else if (code is >= 1 and <= 0xAF)
          nextHeader = -1;
        else if (sawPicture && nextHeader < 0 && code is 0xB3 or 0xB8)
          nextHeader = position;
      }
      if (start < bytes.Length)
        yield return _VideoPacket(bytes.AsMemory(start), first ? pts : null, first && initialKey);
    }

    CodedPacket _VideoPacket(ReadOnlyMemory<byte> bytes, long? pts, bool fallbackKey) {
      var isKey = fallbackKey;
      foreach (var (position, code) in MpegVideoReader.StartCodes(bytes)) {
        if (code == 0xB3)
          isKey = true;
        if (code == 0 && position + 5 < bytes.Length) {
          isKey |= ((bytes.Span[position + 5] >> 3) & 7) == 1;
          break;
        }
      }
      return new(container._indices[Video], bytes, pts, IsKeyFrame: isKey);
    }

    CodedPacket? _FinishAudio() {
      var bytes = audio.ToArray();
      audio.SetLength(0);
      if (audioSubtype is 3 or 9) {
        var offset = _FindPes(bytes, audioSubtype == 9 ? (byte)0xBD : Audio);
        if (offset < 0 || bytes.Length - offset < 7)
          return null;
        var modern = (bytes[offset + 6] & 0x80) != 0;
        var headerSize = audioSubtype == 9 ? 14 : container._series2 || modern ? 16 : 11;
        var ptsOffset = audioSubtype == 9 || modern ? 9 : 6;
        if (bytes.Length - offset < Math.Max(headerSize, ptsOffset + 5))
          return null;
        audioPts = _Pts(bytes.AsSpan(offset + ptsOffset, 5));
        // Audio bytes can precede a PES header in the same record.
        bytes = [.. bytes.AsSpan(0, offset), .. bytes.AsSpan(offset + headerSize)];
      }
      if (container._series2 && container._ac3 && bytes.Length == 1538)
        bytes = bytes[..1536];
      if (bytes.Length == 0)
        return null;
      var packet = new CodedPacket(container._indices[Audio], bytes, audioPts, audioPts, IsKeyFrame: true);
      audioPts = null;
      return packet;
    }
  }

  // Geometry is carried by the elementary sequence, not by the TY record table.
  // Use the codec's existing parser so the demuxer and decoder cannot disagree.
  private static MpegSequenceHeader? _Sequence(ReadOnlyMemory<byte> data) {
    using var codes = MpegVideoReader.StartCodes(data).GetEnumerator();
    while (codes.MoveNext()) {
      if (codes.Current.Code != MpegVideoReader.SequenceHeaderCode)
        continue;
      var start = codes.Current.Position + 4;
      var hasNext = codes.MoveNext();
      var end = hasNext ? codes.Current.Position : data.Length;
      try {
        var reader = new MpegBitReader(data.Span[start..end]);
        var sequence = MpegSequenceHeader.Parse(ref reader, null);
        if (hasNext && codes.Current.Code == MpegVideoReader.ExtensionStartCode && end + 10 <= data.Length) {
          var extension = new MpegBitReader(data.Span[(end + 4)..]);
          if (extension.ReadBits(4) == 1)
            sequence.ApplySequenceExtension(ref extension);
        }
        return sequence;
      } catch (InvalidDataException) {
        return null;
      }
    }
    return null;
  }

  private static int _Key(Record record)
    => !record.Extended && (record.Type == Video || (record.Type == Audio && record.Subtype is 2 or 3 or 4 or 9))
       || record.Type is 1 or 2 ? record.Type : 0x10000 | record.Type << 8 | record.Subtype;

  private static void _Append(MemoryStream buffer, ReadOnlyMemory<byte> data) {
    if (data.Length > MaxUnitSize - buffer.Length)
      throw new InvalidDataException("TY coded unit exceeds the reassembly limit.");
    buffer.Write(data.Span);
  }

  private static int _FindPes(ReadOnlySpan<byte> data, byte id) {
    for (var i = 0; i < 5 && i + 4 <= data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && data[i + 3] == id)
        return i;
    return -1;
  }

  private static long? _Pts(ReadOnlySpan<byte> p)
    => (p[0] & p[2] & p[4] & 1) == 0 ? null
      : ((long)(p[0] & 0x0E) << 29) | ((long)p[1] << 22) | ((long)(p[2] & 0xFE) << 14) | ((long)p[3] << 7) | (long)(p[4] >> 1);

  private static IEnumerable<Record[]?> _Chunks(ReadOnlyMemory<byte> data) {
    for (var offset = 0; offset <= data.Length - ChunkSize; offset += ChunkSize) {
      var chunk = data.Slice(offset, ChunkSize);
      if (BinaryPrimitives.ReadUInt32BigEndian(chunk.Span) == MasterMagic)
        continue;
      yield return _ReadChunk(chunk);
    }
  }

  private static Record[]? _ReadChunk(ReadOnlyMemory<byte> chunk) {
    var span = chunk.Span;
    var count = (span[3] & 0x80) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(span) : span[0];
    if (count > (ChunkSize - 4) / 16)
      return null;
    var offset = 4 + 16 * count;
    var records = new Record[count];
    for (var i = 0; i < count; ++i) {
      var h = span.Slice(4 + 16 * i, 16);
      var subtype = (byte)(h[2] & 15);
      var extended = (h[0] & 0x80) != 0;
      if (extended) {
        records[i] = new(h[3], subtype, new byte[] { (byte)((h[0] << 4) | (h[1] >> 4)), (byte)((h[1] << 4) | (h[2] >> 4)) }, true);
        continue;
      }
      var size = (h[0] << 12) | (h[1] << 4) | (h[2] >> 4);
      if (size > ChunkSize - offset)
        return null;
      records[i] = new(h[3], subtype, chunk.Slice(offset, size), false);
      offset += size;
    }
    return records;
  }
}
