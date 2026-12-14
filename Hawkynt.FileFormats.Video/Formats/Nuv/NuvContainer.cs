using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Demultiplexes NuppelVideo and MythTV recordings without decoding their packets.</summary>
[FormatMimeType("video/x-nuv")]
public sealed class NuvContainer : IVideoContainerReader<NuvContainer> {

  internal const int HeaderSize = 72;
  internal const int RecordSize = 12;
  internal const int ExtensionSize = 512;
  internal const int MaxPayload = 0xFFFFFF;
  internal static readonly CodecTag NativeCodec = CodecTag.FromCharacters("NUV ");
  internal static readonly CodecTag MythCodec = CodecTag.FromCharacters("RJPG");
  internal static bool IsNativeCodec(CodecTag codec)
    => codec.EqualsIgnoringCase(NativeCodec) || codec.EqualsIgnoringCase(MythCodec)
      || codec.EqualsIgnoringCase(CodecTag.FromCharacters("NUV1"));

  internal static readonly CodecTag PcmCodec = CodecTag.FromCharacters("RAWA");
  internal static readonly CodecTag Mp3Codec = CodecTag.FromCharacters("LAME");
  internal static readonly CodecTag TextCodec = CodecTag.FromCharacters("NUVT");
  internal static readonly Rational Milliseconds = new(1, 1000);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly int _firstPacket;
  private readonly int _video;
  private readonly int _audio;
  private readonly int _text;
  private readonly ReadOnlyMemory<byte> _extension;
  private readonly Lazy<(CodedPacket[] Keys, bool ValidTable)> _keyFrames;

  private NuvContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Missing or incomplete NUV file header.");

    this._data = data;
    var header = data.Span[..HeaderSize];
    var videoCount = _Int(header[56..]);
    var audioCount = _Int(header[60..]);
    var textCount = _Int(header[64..]);
    if (videoCount < -1 || audioCount < -1 || textCount < -1)
      throw new InvalidDataException("NUV declares an invalid stream packet count.");
    var width = _Int(header[20..]);
    var height = _Int(header[24..]);
    var fps = _Double(header[48..]);
    if (videoCount != 0 && (width <= 0 || height <= 0 || !double.IsFinite(fps) || fps < 0))
      throw new InvalidDataException("Invalid NUV video geometry or frame rate.");

    ReadOnlyMemory<byte> codecData = default;
    ReadOnlyMemory<byte> extension = default;
    var haveCodecData = false;
    var at = HeaderSize;
    // The configuration records precede media. Do not inspect media payloads during opening.
    while (at < data.Length && data.Span[at] is (byte)'D' or (byte)'X') {
      var record = _ReadRecord(data, at);
      var prefix = record.Span;
      if (prefix[0] == 'D') {
        if (haveCodecData)
          break;
        if (prefix[1] is not ((byte)'R' or (byte)'F'))
          throw new NotSupportedException($"NUV compressor data subtype {(char)prefix[1]} is not supported.");
        codecData = record[RecordSize..];
        haveCodecData = true;
      } else if (prefix[0] == 'X') {
        if (!extension.IsEmpty || record.Length != RecordSize + ExtensionSize)
          throw new InvalidDataException("Invalid NUV X extended header.");
        extension = record[RecordSize..];
      }
      at += record.Length;
    }
    // Include leading synchronization records in the walk so Q offsets can name them.
    this._firstPacket = at;
    this._extension = extension;
    this._keyFrames = new(this._BuildKeyFrameIndex);

    var ext = extension.Span;
    var videoCodec = ext.IsEmpty ? NativeCodec : new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(ext[4..]));
    var audioCodec = ext.IsEmpty ? PcmCodec : new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(ext[8..]));
    var rate = ext.IsEmpty ? 44100 : _Int(ext[12..]);
    var bits = ext.IsEmpty ? 16 : _Int(ext[16..]);
    var channels = ext.IsEmpty ? 2 : _Int(ext[20..]);
    if (audioCount != 0 && (rate <= 0 || channels <= 0 || bits < 0))
      throw new InvalidDataException("Invalid NUV audio geometry.");

    // Keep the original header and extension together on the first stream, including the aspect,
    // desired dimensions, scan mode and encoder parameters that the generic stream model lacks.
    byte[] privateData = [..header, ..ext];
    var streams = new List<MediaStreamInfo>(3);
    this._video = videoCount == 0 ? -1 : streams.Count;
    if (this._video >= 0)
      streams.Add(new() {
        Index = this._video, Kind = MediaStreamKind.Video, Codec = videoCodec,
        CodecId = IsNativeCodec(videoCodec) ? "nuv" : null,
        Width = width, Height = height, FrameRate = _Rate(fps), TimeBase = Milliseconds,
        BitsPerPixel = IsNativeCodec(videoCodec) ? 12 : 0,
        DeclaredFrameCount = videoCount < 0 ? null : videoCount,
        CodecPrivateData = codecData, ContainerPrivateData = privateData,
      });
    this._audio = audioCount == 0 ? -1 : streams.Count;
    if (this._audio >= 0)
      streams.Add(new() {
        Index = this._audio, Kind = MediaStreamKind.Audio, Codec = audioCodec,
        SampleRate = rate, Channels = channels, BitsPerSample = bits, TimeBase = Milliseconds,
        DeclaredFrameCount = audioCount < 0 ? null : audioCount,
        CodecId = audioCodec.EqualsIgnoringCase(PcmCodec) && bits == 16 ? "A_PCM/INT/LIT"
          : audioCodec.EqualsIgnoringCase(Mp3Codec) ? "A_MPEG/L3" : null,
        ContainerPrivateData = streams.Count == 0 ? privateData : default,
      });
    this._text = textCount == 0 ? -1 : streams.Count;
    if (this._text >= 0)
      streams.Add(new() {
        Index = this._text, Kind = MediaStreamKind.Subtitle, Codec = TextCodec,
        TimeBase = Milliseconds, DeclaredFrameCount = textCount < 0 ? null : textCount,
        ContainerPrivateData = streams.Count == 0 ? privateData : default,
      });
    if (streams.Count == 0)
      throw new InvalidDataException("NUV declares no streams.");
    this._streams = streams.AsReadOnly();
  }

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];
  public ReadOnlyMemory<byte> Data => this._data;
  public bool IsMythTv => this._data.Span[..12].SequenceEqual("MythTVVideo\0"u8);
  public string Version => Encoding.ASCII.GetString(this._data.Span.Slice(12, 5)).TrimEnd('\0');
  public int DesiredWidth => _Int(this._data.Span[28..]);
  public int DesiredHeight => _Int(this._data.Span[32..]);
  public char ScanMode => (char)this._data.Span[36];
  public double Aspect => _Double(this._data.Span[40..]);
  public int KeyFrameDistance => _Int(this._data.Span[68..]);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && (header[..12].SequenceEqual("NuppelVideo\0"u8)
      || header[..12].SequenceEqual("MythTVVideo\0"u8)) ? true : null;

  public static NuvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static NuvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static NuvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NuvContainer container) => container._streams;

  public static VideoMetadata Metadata(NuvContainer container) => new() {
    Streams = container._streams.Select(static stream => new MediaStreamMetadata(stream.Index, stream.Kind, stream.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container) {
    foreach (var (_, packet) in _ReadLocatedPackets(container))
      yield return packet;
  }

  private static IEnumerable<(int Offset, CodedPacket Packet)> _ReadLocatedPackets(NuvContainer container) {
    var data = container._data;
    var quantizerChanged = false;
    for (var at = container._firstPacket; at < data.Length;) {
      var offset = at;
      // As FFmpeg's nuv_packet does, a recording cut off mid-record ends the walk: a partial header
      // stops it, and a partial payload is handed out as the bytes that are there.
      if (at > data.Length - RecordSize)
        yield break;
      var record = _ReadRecordToEnd(data, at);
      at += record.Length;
      var header = record.Span[..RecordSize];
      var type = header[0];
      if (type == 'S' && header[1] == 'M')
        throw new NotSupportedException("NUV S/M dynamic file header changes cannot be represented by a fixed stream description.");
      if (type is (byte)'R' or (byte)'S' or (byte)'Q' or (byte)'K')
        continue;
      var stream = type switch {
        (byte)'V' or (byte)'D' => container._video,
        (byte)'A' => container._audio,
        (byte)'T' => container._text,
        _ => throw new NotSupportedException($"NUV record type {(char)type} is not supported."),
      };
      if (stream < 0)
        throw new InvalidDataException($"NUV record {(char)type} has no declared stream.");
      var native = stream == container._video && IsNativeCodec(container._streams[stream].Codec);
      if (type == 'D' && !native)
        throw new NotSupportedException("NUV midstream non-RTjpeg compressor data is not supported.");
      if (type == 'D') {
        if (header[1] != 'R')
          throw new NotSupportedException($"NUV midstream compressor subtype {(char)header[1]} is not supported.");
        quantizerChanged = true;
      }
      // FFmpeg reads the 32-bit millisecond clock with 32-bit wrap-around, so the recordings whose
      // audio starts a few milliseconds before the picture carry small negative times.
      var timestamp = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
      // A cold codec restart cannot reconstruct a repeat frame or earlier quantizer updates.
      var key = type == 'A' || (header[2] == 0 && (!native
        || type == 'V' && header[1] != 'L' && !quantizerChanged));
      yield return (offset, new(stream, native ? record : record[RecordSize..],
        PresentationTimestamp: timestamp, DecodeTimestamp: timestamp,
        IsKeyFrame: key,
        ContainerPrivateData: native ? default : record[..RecordSize]));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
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
    foreach (var (offset, packet) in _ReadLocatedPackets(this))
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
    if (tableOffset < this._firstPacket || tableOffset > this._data.Length - RecordSize)
      return false;
    try {
      // Only accept offsets reached by walking real record boundaries, not byte patterns in a payload.
      var boundaries = new HashSet<int>();
      for (var at = this._firstPacket; at < this._data.Length;) {
        var record = _ReadRecord(this._data, at);
        if (record.Span[0] is (byte)'R' or (byte)'S' or (byte)'Q' or (byte)'K' || keys.ContainsKey(at))
          boundaries.Add(at);
        at += record.Length;
      }
      if (!boundaries.Contains((int)tableOffset))
        return false;
      var table = _ReadRecord(this._data, (int)tableOffset).Span;
      if (table[0] != 'Q' || table.Length == RecordSize || (table.Length - RecordSize) % 12 != 0)
        return false;
      if (adjustmentOffset != 0) {
        if (adjustmentOffset < this._firstPacket || adjustmentOffset > this._data.Length - RecordSize
            || !boundaries.Contains((int)adjustmentOffset))
          return false;
        var adjustment = _ReadRecord(this._data, (int)adjustmentOffset).Span;
        if (adjustment[0] != 'K' || (adjustment.Length - RecordSize) % 8 != 0)
          return false;
        // K corrects frame ordinals, not the actual millisecond timestamps used here.
      }
      long previousOffset = -1;
      var previousNumber = -1;
      for (var at = RecordSize; at < table.Length; at += 12) {
        var offset = BinaryPrimitives.ReadInt64LittleEndian(table[at..]);
        var number = _Int(table[(at + 8)..]);
        if (offset <= previousOffset || offset < this._firstPacket || offset >= tableOffset
            || number <= previousNumber || !boundaries.Contains((int)offset))
          return false;
        previousOffset = offset;
        previousNumber = number;
        // The original recorder points just after R, at the S/V and S/A sync records.
        var position = (int)offset;
        while (position < tableOffset) {
          var record = _ReadRecord(this._data, position);
          if (record.Span[0] is not ((byte)'R' or (byte)'S'))
            break;
          position += record.Length;
        }
        if (!keys.TryGetValue(position, out var packet))
          return false;
        if (!indexed.TryAdd(position, packet))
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
    var header = data.Span.Slice(at, RecordSize);
    var size = header[0] == 'R' ? 0 : _Int(header[8..]) & MaxPayload;
    if (size > data.Length - at - RecordSize)
      throw new InvalidDataException($"Truncated NUV record payload at {at}.");
    return data.Slice(at, RecordSize + size);
  }

  private static ReadOnlyMemory<byte> _ReadRecordToEnd(ReadOnlyMemory<byte> data, int at) {
    var header = data.Span.Slice(at, RecordSize);
    var size = header[0] == 'R' ? 0 : _Int(header[8..]) & MaxPayload;
    return data.Slice(at, RecordSize + Math.Min(size, data.Length - at - RecordSize));
  }

  private static int _Int(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
  private static double _Double(ReadOnlySpan<byte> bytes) => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(bytes));

  private static Rational _Rate(double fps) {
    if (fps <= 0 || fps > int.MaxValue)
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
