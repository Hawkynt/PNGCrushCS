using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Demultiplexes NuppelVideo and MythTV recordings without decoding their packets.</summary>
/// <remarks>Header and record layout adapted from FFmpeg libavformat/nuv.c, copyright 2006
/// Reimar Doeffinger, LGPL-2.1-or-later; see the notice beside the RTJPEG codec.</remarks>
[FormatDetectionPriority(56)]
[FormatMimeType("video/x-nuv")]
public sealed class NuvContainer : IVideoContainerReader<NuvContainer> {
  internal const int HeaderSize = 72;
  internal const int RecordSize = 12;
  internal const int ExtensionSize = 512;
  internal const int MaxPayload = 0xFFFFFF;

  internal static readonly CodecTag PcmCodec = CodecTag.FromCharacters("RAWA");
  internal static readonly CodecTag Mp3Codec = CodecTag.FromCharacters("LAME");
  internal static readonly CodecTag TextCodec = CodecTag.FromCharacters("NUVT");
  private static readonly CodecTag _NativeAlias = CodecTag.FromCharacters("NUV1");
  private static readonly Rational _Milliseconds = new(1, 1000);

  /// <summary>Whether a video codec tag names the native RTJPEG/LZO/raw codec rather than a foreign one.</summary>
  internal static bool IsNativeCodec(CodecTag codec)
    => codec.EqualsIgnoringCase(NuvVideoDecoder.Tag) || codec.EqualsIgnoringCase(NuvVideoDecoder.MythTag)
      || codec.EqualsIgnoringCase(_NativeAlias);

  private readonly MediaStreamInfo[] _streams;
  private readonly int _firstQuantizerOffset;
  private readonly int _video;
  private readonly int _audio;
  private readonly int _text;
  private readonly ReadOnlyMemory<byte> _extension;
  private readonly Lazy<(CodedPacket[] Keys, bool ValidTable)> _keyFrames;
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("NuppelVideo\0"u8) || header.StartsWith("MythTVVideo\0"u8) ? true : null;

  public static NuvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static NuvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static NuvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private NuvContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid NuppelVideo file header.");
    var videoCount = _Int(span, 56);
    var audioCount = _Int(span, 60);
    var textCount = _Int(span, 64);
    if (videoCount < -1 || audioCount < -1 || textCount < -1)
      throw new InvalidDataException("NUV declares an invalid stream packet count.");
    var fps = _Double(span, 48);
    if (!double.IsFinite(fps) || fps < 0 || fps > 10000)
      throw new InvalidDataException("Invalid NUV frame rate.");

    // Like FFmpeg's get_codec_data, look past navigation records for the stream configuration:
    // the first D record is the video codec data, X the MythTV extended header.
    ReadOnlyMemory<byte> codecData = default;
    ReadOnlyMemory<byte> extension = default;
    this._firstQuantizerOffset = -1;
    for (var pos = HeaderSize; pos < data.Length;) {
      var type = span[pos];
      if (type is (byte)'V' or (byte)'A' or (byte)'T')
        break;
      var record = _ReadRecord(data, pos);
      if (type == (byte)'D' && record.Span[1] is (byte)'R' or (byte)'F' && this._firstQuantizerOffset < 0) {
        codecData = record[RecordSize..];
        this._firstQuantizerOffset = pos;
      } else if (type == (byte)'X') {
        if (!extension.IsEmpty || record.Length != RecordSize + ExtensionSize)
          throw new InvalidDataException("Invalid NUV X extended header.");
        extension = record[RecordSize..];
      }
      pos += record.Length;
    }
    this._extension = extension;
    this._keyFrames = new(this._BuildKeyFrameIndex);

    var ext = extension.Span;
    var videoCodec = ext.IsEmpty ? NuvVideoDecoder.Tag : new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(ext[4..]));
    var audioCodec = ext.IsEmpty ? PcmCodec : new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(ext[8..]));
    var sampleRate = ext.IsEmpty ? 44100 : _Int(ext, 12);
    var bits = ext.IsEmpty ? 16 : _Int(ext, 16);
    var channels = ext.IsEmpty ? 2 : _Int(ext, 20);
    if (audioCount != 0 && (sampleRate <= 0 || channels <= 0 || bits < 0))
      throw new InvalidDataException("Invalid MythTV audio parameters.");

    // Keep the original header and extension together on the first stream: the aspect, desired
    // dimensions, scan mode and encoder parameters have no place in the generic stream model.
    byte[] privateData = [.. span[..HeaderSize], .. ext];
    var streams = new List<MediaStreamInfo>(3);
    this._video = videoCount == 0 ? -1 : streams.Count;
    if (this._video >= 0) {
      var native = IsNativeCodec(videoCodec);
      int width, height;
      if (native)
        (width, height) = NuvVideoDecoder.Geometry(_Int(span, 20), _Int(span, 24));
      else if ((width = _Int(span, 20)) <= 0 || (height = _Int(span, 24)) <= 0)
        throw new InvalidDataException("Invalid NUV video geometry.");
      streams.Add(new() {
        Index = this._video, Kind = MediaStreamKind.Video, Codec = videoCodec,
        CodecId = native ? "nuv" : null, Width = width, Height = height, BitsPerPixel = native ? 12 : 0,
        TimeBase = _Milliseconds, FrameRate = _Rate(fps), DeclaredFrameCount = videoCount < 0 ? null : videoCount,
        CodecPrivateData = codecData, ContainerPrivateData = privateData,
      });
    }
    this._audio = audioCount == 0 ? -1 : streams.Count;
    if (this._audio >= 0)
      streams.Add(new() {
        Index = this._audio, Kind = MediaStreamKind.Audio, Codec = audioCodec,
        CodecId = audioCodec.EqualsIgnoringCase(PcmCodec) && bits == 16 ? "A_PCM/INT/LIT"
          : audioCodec.EqualsIgnoringCase(Mp3Codec) ? "A_MPEG/L3" : null,
        SampleRate = sampleRate, Channels = channels, BitsPerSample = bits,
        TimeBase = _Milliseconds, DeclaredFrameCount = audioCount < 0 ? null : audioCount,
        ContainerPrivateData = streams.Count == 0 ? privateData : default,
      });
    this._text = textCount == 0 ? -1 : streams.Count;
    if (this._text >= 0)
      streams.Add(new() {
        Index = this._text, Kind = MediaStreamKind.Subtitle, Codec = TextCodec,
        TimeBase = _Milliseconds, DeclaredFrameCount = textCount < 0 ? null : textCount,
        ContainerPrivateData = streams.Count == 0 ? privateData : default,
      });
    if (streams.Count == 0)
      throw new InvalidDataException("NUV declares no streams.");
    this._streams = [.. streams];
  }

  public bool IsMythTv => this.Data.Span.StartsWith("MythTVVideo\0"u8);
  public string Version => Encoding.ASCII.GetString(this.Data.Span.Slice(12, 5)).TrimEnd('\0');
  public int DesiredWidth => _Int(this.Data.Span, 28);
  public int DesiredHeight => _Int(this.Data.Span, 32);
  public char ScanMode => (char)this.Data.Span[36];
  public double Aspect => _Double(this.Data.Span, 40);
  public int KeyFrameDistance => _Int(this.Data.Span, 68);

  public static IReadOnlyList<MediaStreamInfo> Streams(NuvContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var (_, packet) in container._ReadLocatedPackets())
      yield return packet;
  }

  private IEnumerable<(int Offset, CodedPacket Packet)> _ReadLocatedPackets() {
    var data = this.Data;
    var quantizerChanged = false;
    for (var pos = HeaderSize; pos < data.Length;) {
      var offset = pos;
      // As FFmpeg's nuv_packet does, a recording cut off mid-record ends the walk: a partial header
      // stops it, and a partial payload is handed out as the bytes that are there.
      if (pos > data.Length - RecordSize)
        yield break;
      var record = _ReadRecordToEnd(data, pos);
      pos += record.Length;
      var header = record.Span[..RecordSize];
      var type = header[0];
      var subtype = header[1];
      if (type == (byte)'S' && subtype == (byte)'M')
        throw new NotSupportedException("NUV S/M dynamic file header changes cannot be represented by a fixed stream description.");
      // The configuration D record is the stream description, not a packet.
      if (offset == this._firstQuantizerOffset)
        continue;
      var stream = type switch {
        (byte)'V' or (byte)'D' => this._video,
        (byte)'A' => this._audio,
        (byte)'T' => this._text,
        // Navigation (R, S), indexes (Q, K), the extended header and unknown records are skipped, as FFmpeg does.
        _ => -1,
      };
      if (stream < 0)
        continue;
      var timestamp = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
      // FFmpeg reads the 32-bit millisecond clock with 32-bit wrap-around, so the recordings whose
      // audio starts a few milliseconds before the picture carry small negative times.
      var native = stream == this._video && IsNativeCodec(this._streams[stream].Codec);
      bool key;
      if (type == (byte)'D') {
        // Only RTJPEG quantizer updates are codec state; FFmpeg skips every other compressor record.
        if (!native || subtype != (byte)'R')
          continue;
        // A later quantizer record is decoder state, not part of the stream description.
        // Do not advertise a cold restart point that would omit that state.
        quantizerChanged = true;
        key = false;
      } else if (native)
        // Raw and black pictures restart the codec whatever the key byte says; a repeat cannot.
        key = !quantizerChanged && subtype != (byte)'L'
          && (subtype is not ((byte)'1' or (byte)'2') || header[2] == 0);
      else
        key = type == (byte)'A' || header[2] == 0;
      yield return (offset, native
        ? new(stream, record, timestamp, timestamp, IsKeyFrame: key)
        : new(stream, record[RecordSize..], timestamp, timestamp, IsKeyFrame: key, ContainerPrivateData: record[..RecordSize]));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(NuvContainer container) {
    var streams = new MediaStreamMetadata[container._streams.Length];
    for (var i = 0; i < streams.Length; ++i) {
      var stream = container._streams[i];
      streams[i] = new(stream.Index, stream.Kind, stream.Codec);
    }
    return new() { Streams = streams };
  }

  /// <summary>Whether the optional MythTV Q seek table resolves to valid video restart points.</summary>
  public bool HasValidSeekTable => this._keyFrames.Value.ValidTable;

  /// <summary>Finds the latest safe video restart at or before a millisecond timestamp.
  /// The first lookup validates the optional on-disk table and builds the complete index;
  /// subsequent lookups are binary searches over actual packet timestamps.</summary>
  public CodedPacket? FindKeyFrame(uint timestamp) {
    var keys = this._keyFrames.Value.Keys;
    var low = 0;
    var high = keys.Length;
    while (low < high) {
      var middle = low + (high - low) / 2;
      if (keys[middle].PresentationTimestamp <= timestamp)
        low = middle + 1;
      else
        high = middle;
    }
    return low == 0 ? null : keys[low - 1];
  }

  private (CodedPacket[] Keys, bool ValidTable) _BuildKeyFrameIndex() {
    if (this._video < 0)
      return ([], false);

    var keys = new Dictionary<int, CodedPacket>();
    foreach (var (offset, packet) in this._ReadLocatedPackets())
      if (packet.StreamIndex == this._video && packet.IsKeyFrame)
        keys.Add(offset, packet);

    var indexed = new Dictionary<int, CodedPacket>();
    var valid = this._TryReadSeekTable(keys, indexed);
    // Keep every restart point, including those omitted by a sparse or damaged table.
    if (!valid)
      indexed.Clear();
    foreach (var (offset, packet) in keys)
      indexed.TryAdd(offset, packet);
    return (indexed.OrderBy(static p => p.Value.PresentationTimestamp).ThenBy(static p => p.Key)
      .Select(static p => p.Value).ToArray(), valid);
  }

  private bool _TryReadSeekTable(Dictionary<int, CodedPacket> keys, Dictionary<int, CodedPacket> indexed) {
    if (this._extension.IsEmpty)
      return false;
    var ext = this._extension.Span;
    var tableOffset = BinaryPrimitives.ReadInt64LittleEndian(ext[60..]);
    var adjustmentOffset = BinaryPrimitives.ReadInt64LittleEndian(ext[68..]);
    if (tableOffset < HeaderSize || tableOffset > this.Data.Length - RecordSize)
      return false;
    try {
      // Only accept offsets reached by walking real record boundaries, not byte patterns in a payload.
      var boundaries = new HashSet<int>();
      for (var at = HeaderSize; at < this.Data.Length;) {
        var record = _ReadRecord(this.Data, at);
        if (record.Span[0] is (byte)'R' or (byte)'S' or (byte)'Q' or (byte)'K' || keys.ContainsKey(at))
          boundaries.Add(at);
        at += record.Length;
      }
      if (!boundaries.Contains((int)tableOffset))
        return false;
      var table = _ReadRecord(this.Data, (int)tableOffset).Span;
      if (table[0] != 'Q' || table.Length == RecordSize || (table.Length - RecordSize) % 12 != 0)
        return false;
      if (adjustmentOffset != 0) {
        if (adjustmentOffset < HeaderSize || adjustmentOffset > this.Data.Length - RecordSize
            || !boundaries.Contains((int)adjustmentOffset))
          return false;
        var adjustment = _ReadRecord(this.Data, (int)adjustmentOffset).Span;
        if (adjustment[0] != 'K' || (adjustment.Length - RecordSize) % 8 != 0)
          return false;
        // K corrects frame ordinals, not the actual millisecond timestamps used here.
      }
      long previousOffset = -1;
      var previousNumber = -1;
      for (var at = RecordSize; at < table.Length; at += 12) {
        var offset = BinaryPrimitives.ReadInt64LittleEndian(table[at..]);
        var number = _Int(table, at + 8);
        if (offset <= previousOffset || offset < HeaderSize || offset >= tableOffset
            || number <= previousNumber || !boundaries.Contains((int)offset))
          return false;
        previousOffset = offset;
        previousNumber = number;
        // The original recorder points just after R, at the S/V and S/A sync records.
        var position = (int)offset;
        while (position < tableOffset) {
          var record = _ReadRecord(this.Data, position);
          if (record.Span[0] is not ((byte)'R' or (byte)'S'))
            break;
          position += record.Length;
        }
        if (!keys.TryGetValue(position, out var packet) || !indexed.TryAdd(position, packet))
          return false;
      }
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static ReadOnlyMemory<byte> _ReadRecord(ReadOnlyMemory<byte> data, int at) {
    if (at > data.Length - RecordSize)
      throw new InvalidDataException($"Truncated NUV record header at {at}.");
    var size = _PayloadSize(data.Span[at..]);
    if (size > data.Length - at - RecordSize)
      throw new InvalidDataException($"Truncated NUV record payload at {at}.");
    return data.Slice(at, RecordSize + size);
  }

  private static ReadOnlyMemory<byte> _ReadRecordToEnd(ReadOnlyMemory<byte> data, int at)
    => data.Slice(at, RecordSize + Math.Min(_PayloadSize(data.Span[at..]), data.Length - at - RecordSize));

  // R seek markers are exactly 12 bytes whatever their apparent length field holds.
  private static int _PayloadSize(ReadOnlySpan<byte> header)
    => header[0] == (byte)'R' ? 0 : NuvVideoDecoder.PayloadLength(header);

  private static int _Int(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

  private static double _Double(ReadOnlySpan<byte> data, int offset)
    => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data[offset..]));

  private static Rational _Rate(double fps) {
    if (fps <= 0)
      return Rational.Unknown;
    // The common fractional television rates are exact ratios even though the wire stores a double.
    var ntsc = Math.Round(fps * 1001);
    if (Math.Abs(fps - ntsc / 1001) < 1e-9)
      return _Reduce((long)ntsc, 1001);
    return _Reduce((long)Math.Round(fps * 1000000), 1000000);
  }

  private static Rational _Reduce(long numerator, long denominator) {
    var a = numerator;
    var b = denominator;
    while (b != 0)
      (a, b) = (b, a % b);
    return new(numerator / a, denominator / a);
  }
}
