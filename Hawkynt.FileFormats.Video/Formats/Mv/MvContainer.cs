using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Mv;

/// <summary>Indexed Silicon Graphics Movie (MOVI) versions 2 and 3.</summary>
[FormatMimeType("video/x-sgi-movie")]
[FormatDetectionPriority(20)]
public sealed class MvContainer : IVideoContainerReader<MvContainer> {
  private readonly record struct Entry(int Stream, long Offset, long Size, long Pts, long Duration);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo[] _streams;
  private readonly Entry[][] _index;
  private readonly VideoMetadata _metadata;

  private MvContainer(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams, Entry[][] index, VideoMetadata metadata) {
    this._data = data;
    this._streams = streams;
    this._index = index;
    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".mv";
  public static string[] FileExtensions => [".mv", ".mov"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..4].SequenceEqual("MOVI"u8)
       && (BinaryPrimitives.ReadUInt16BigEndian(header[4..]) is 1 or 2
           || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 3);

  public static MvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MvContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));
  public static IReadOnlyList<MediaStreamInfo> Streams(MvContainer container) => container._streams;
  public static VideoMetadata Metadata(MvContainer container) => container._metadata;

  public static IEnumerable<CodedPacket> ReadPackets(MvContainer container) {
    // Match the reference demuxer's audio-first, round-robin directory walk.
    var count = container._index.Max(entries => entries.Length);
    for (var i = 0; i < count; ++i)
      foreach (var entries in container._index)
        if (i < entries.Length)
          yield return container._Packet(entries[i]);
  }

  public static IEnumerable<CodedPacket> ReadPackets(MvContainer container, int streamIndex) {
    if ((uint)streamIndex >= (uint)container._index.Length)
      yield break;
    foreach (var entry in container._index[streamIndex])
      yield return container._Packet(entry);
  }

  private CodedPacket _Packet(Entry entry) {
    if (entry.Offset > this._data.Length || entry.Size > this._data.Length - entry.Offset)
      throw new InvalidDataException("Truncated SGI Movie packet.");
    return new(entry.Stream, this._data.Slice((int)entry.Offset, (int)entry.Size),
      entry.Pts, entry.Pts, entry.Duration, true);
  }

  private static MvContainer _Open(ReadOnlyMemory<byte> data) {
    var cursor = new Cursor(data);
    if (!cursor.Take(4).SequenceEqual("MOVI"u8))
      throw new InvalidDataException("Missing SGI Movie signature MOVI.");
    var version = cursor.U16();
    if (version == 2)
      return _ReadTwo(data, cursor);
    if (version == 0) {
      version = cursor.U16();
      if (version == 3)
        return _ReadThree(data, cursor);
    }
    throw new NotSupportedException($"SGI Movie version {version} is not supported.");
  }

  private static MvContainer _ReadTwo(ReadOnlyMemory<byte> data, Cursor cursor) {
    cursor.Take(10);
    var rate = _Rate(BitConverter.Int64BitsToDouble(unchecked((long)cursor.U64())));
    var sound = cursor.U16() switch {
      1 => true,
      2 => false,
      _ => throw new InvalidDataException("Invalid SGI Movie sound mode."),
    };
    cursor.Take(2);
    var count = cursor.Int();
    var compression = cursor.U32().ToString(CultureInfo.InvariantCulture);
    var width = cursor.Int();
    var height = cursor.Int();
    cursor.Take(12);
    // Silent version-2 headers have meaningless audio fields.
    var sampleRate = sound ? cursor.Int() : 0;
    var sampleWidth = sound ? cursor.Int() : 0;
    var audioFormat = sound ? cursor.U32().ToString(CultureInfo.InvariantCulture) : string.Empty;
    var channels = sound ? cursor.Int() : 0;
    cursor.Take(sound ? 8 : 24);
    var title = _Text(cursor.Take(128));
    var comment = _Text(cursor.Take(256));
    cursor.Take(128);
    cursor.CheckCount(count, 20);

    var streams = new List<MediaStreamInfo>();
    if (sound)
      streams.Add(_Audio(0, count, sampleRate, sampleWidth, channels, audioFormat, "100"));
    var video = _Video(streams.Count, count, width, height, rate, compression, true, false);
    streams.Add(video);
    var videoIndex = new Entry[count];
    var audioIndex = sound ? new Entry[count] : [];
    long pts = 0;
    for (var i = 0; i < count; ++i) {
      var offset = (long)cursor.U32();
      var audioSize = cursor.U32();
      var videoSize = cursor.U32();
      cursor.Take(8);
      if (sound) {
        var duration = _AudioDuration(streams[0], audioSize);
        audioIndex[i] = new(0, offset, audioSize, pts, duration);
        pts += duration;
      }
      videoIndex[i] = new(video.Index, offset + audioSize, videoSize, i, 1);
    }
    return _Finish(data, cursor.Position, [.. streams], sound ? [audioIndex, videoIndex] : [videoIndex], title, comment);
  }

  private static MvContainer _ReadThree(ReadOnlyMemory<byte> data, Cursor cursor) {
    cursor.Take(4);
    var global = cursor.Table();
    var audioCount = _Int(global, "__NUM_A_TRACKS", 0);
    var videoCount = _Int(global, "__NUM_I_TRACKS", 0);
    if (audioCount > 1 || videoCount > 1)
      throw new NotSupportedException("SGI Movie multiple audio or video tracks are not supported.");
    if (audioCount + videoCount == 0)
      throw new InvalidDataException("SGI Movie has no tracks.");
    var streams = new List<MediaStreamInfo>();
    var annotations = new List<TextMetadataEntry>();
    _Annotations(annotations, global, "MV:global:", "__NUM_A_TRACKS", "__NUM_I_TRACKS", "TITLE", "COMMENT");
    if (audioCount != 0) {
      var table = cursor.Table();
      streams.Add(_Audio(0, _Int(table, "__DIR_COUNT"), _Int(table, "SAMPLE_RATE"),
        _Int(table, "SAMPLE_WIDTH"), _Int(table, "NUM_CHANNELS"),
        _Get(table, "AUDIO_FORMAT"), _Get(table, "COMPRESSION")));
      _Annotations(annotations, table, "MV:track:0:", "__DIR_COUNT", "SAMPLE_RATE", "SAMPLE_WIDTH", "NUM_CHANNELS", "AUDIO_FORMAT", "COMPRESSION");
    }
    if (videoCount != 0) {
      var table = cursor.Table();
      if (!double.TryParse(_Get(table, "FPS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var fps))
        throw new InvalidDataException("Invalid SGI Movie FPS.");
      var streamIndex = streams.Count;
      var bottomUp = table.GetValueOrDefault("ORIENTATION") == "1101";
      streams.Add(_Video(streamIndex, _Int(table, "__DIR_COUNT"), _Int(table, "WIDTH"), _Int(table, "HEIGHT"),
        _Rate(fps), _Get(table, "COMPRESSION"), false, bottomUp));
      if (bottomUp)
        table.Remove("ORIENTATION");
      _Annotations(annotations, table, $"MV:track:{streamIndex}:", "__DIR_COUNT", "WIDTH", "HEIGHT", "FPS", "COMPRESSION");
    }
    var index = new Entry[streams.Count][];
    foreach (var stream in streams) {
      var count = (int)stream.DeclaredFrameCount!.Value;
      cursor.CheckCount(count, 16);
      var entries = new Entry[count];
      long pts = 0;
      for (var i = 0; i < count; ++i) {
        var offset = cursor.U32();
        var size = cursor.U32();
        cursor.Take(8);
        var duration = stream.Kind == MediaStreamKind.Audio ? _AudioDuration(stream, size) : 1;
        entries[i] = new(stream.Index, offset, size, pts, duration);
        pts += duration;
      }
      index[stream.Index] = entries;
    }
    return _Finish(data, cursor.Position, [.. streams], index, global.GetValueOrDefault("TITLE"), global.GetValueOrDefault("COMMENT"), annotations);
  }

  private static MvContainer _Finish(ReadOnlyMemory<byte> data, int headerEnd, MediaStreamInfo[] streams,
    Entry[][] index, string? title, string? comment, List<TextMetadataEntry>? annotations = null) {
    foreach (var entries in index)
      foreach (var entry in entries)
        if (entry.Size > 0 && entry.Offset < headerEnd)
          throw new InvalidDataException("SGI Movie packet offset points into the header or index.");
    annotations ??= [];
    if (comment != null)
      annotations.Add(new("COMMENT", comment));
    return new(data, streams, index, new() {
      Title = title,
      TextEntries = annotations,
      Streams = streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
    });
  }

  private static void _Annotations(List<TextMetadataEntry> target, Dictionary<string, string> table, string prefix, params string[] structural) {
    foreach (var (key, value) in table)
      if (!structural.Contains(key, StringComparer.Ordinal))
        target.Add(new(prefix + key, value));
  }

  private static MediaStreamInfo _Video(int index, int count, int width, int height, Rational rate,
    string compression, bool versionTwo, bool bottomUp) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("Invalid SGI Movie dimensions.");
    var tag = compression switch {
      "1" => "MVC1",
      "2" => versionTwo ? "ARGB" : "ABGR",
      "3" when !versionTwo => "rle1",
      "10" when !versionTwo => "MJPG",
      "MVC2" when !versionTwo => "MVC2",
      _ => null,
    };
    return new() {
      Index = index, Kind = MediaStreamKind.Video,
      Codec = tag == null ? CodecTag.None : CodecTag.FromCharacters(tag),
      CodecId = tag == null ? $"SGI Movie compression {compression}" : null,
      Width = width, Height = height, BitsPerPixel = compression == "2" ? 32 : 0,
      FrameRate = rate, TimeBase = new(rate.Denominator, rate.Numerator), DeclaredFrameCount = count,
      CodecPrivateData = bottomUp ? "BottomUp"u8.ToArray() : ReadOnlyMemory<byte>.Empty,
    };
  }

  private static MediaStreamInfo _Audio(int index, int count, int rate, int bytes, int channels, string format, string compression) {
    if (rate <= 0 || channels <= 0 || bytes <= 0 || bytes > int.MaxValue / 8)
      throw new InvalidDataException("Invalid SGI Movie audio geometry.");
    var tag = (format, compression, bytes) switch {
      ("401", "100", 1) => "P08S",
      ("401", "100", 2) => "P16B",
      // AUDIO_FORMAT carries the Audio File Library's sample formats: 401 two's complement,
      // 402 unsigned (AF_SAMPFMT_UNSIGNED in libaudiofile's audiofile.h).
      ("402", "100", 1) => "raw ",
      _ => null,
    };
    return new() {
      Index = index, Kind = MediaStreamKind.Audio,
      Codec = tag == null ? CodecTag.None : CodecTag.FromCharacters(tag),
      CodecId = tag == null ? $"SGI Movie audio compression {compression}, format {format}" : null,
      SampleRate = rate, Channels = channels, BitsPerSample = bytes * 8,
      TimeBase = new(1, rate), DeclaredFrameCount = count,
    };
  }

  private static long _AudioDuration(MediaStreamInfo stream, uint size)
    => size / ((long)stream.Channels * (stream.BitsPerSample / 8));

  private static Rational _Rate(double fps) {
    if (!double.IsFinite(fps) || fps <= 0 || fps > int.MaxValue)
      throw new InvalidDataException("Invalid SGI Movie frame rate.");
    // Continued fractions recover common broadcast ratios from their floating point representation.
    long p0 = 0, p1 = 1, q0 = 1, q1 = 0;
    var value = fps;
    for (var i = 0; i < 32; ++i) {
      var a = Math.Floor(value);
      if (a > int.MaxValue)
        break;
      var p = (long)a * p1 + p0;
      var q = (long)a * q1 + q0;
      if (p > int.MaxValue || q > int.MaxValue)
        break;
      (p0, p1, q0, q1) = (p1, p, q1, q);
      if (Math.Abs((double)p / q - fps) <= fps * 1e-12 || value == a)
        break;
      value = 1 / (value - a);
    }
    if (p1 == 0 || q1 == 0)
      throw new InvalidDataException("SGI Movie frame rate is outside the supported rational range.");
    return new(p1, q1);
  }

  private static string _Get(Dictionary<string, string> table, string key)
    => table.TryGetValue(key, out var value) ? value : throw new InvalidDataException($"Missing SGI Movie parameter {key}.");

  private static int _Int(Dictionary<string, string> table, string key, int? fallback = null) {
    if (!table.TryGetValue(key, out var value) && fallback.HasValue)
      return fallback.Value;
    // FFmpeg reads these with strtol: leading digits count and the rest is ignored, so the
    // "16000.000000" an IRIX recorder writes for SAMPLE_RATE is 16000.
    if (value == null || !_TryLeadingInteger(value, out var result) || result < 0)
      throw new InvalidDataException($"Invalid SGI Movie parameter {key}.");
    return result;
  }

  private static bool _TryLeadingInteger(string value, out int result) {
    result = 0;
    var span = value.AsSpan().TrimStart();
    var length = 0;
    if (length < span.Length && span[length] is '+' or '-')
      ++length;
    var digits = length;
    while (length < span.Length && char.IsAsciiDigit(span[length]))
      ++length;
    return length > digits
           && int.TryParse(span[..length], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
  }

  private static string _Text(ReadOnlySpan<byte> bytes) {
    var end = bytes.IndexOf((byte)0);
    return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
  }

  private sealed class Cursor(ReadOnlyMemory<byte> data) {
    public int Position { get; private set; }

    public ReadOnlySpan<byte> Take(int size) {
      if (size < 0 || size > data.Length - this.Position)
        throw new InvalidDataException("Truncated SGI Movie header or index.");
      var result = data.Span.Slice(this.Position, size);
      this.Position += size;
      return result;
    }

    public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));
    public ulong U64() => BinaryPrimitives.ReadUInt64BigEndian(this.Take(8));
    public int Int() {
      var value = this.U32();
      return value <= int.MaxValue ? (int)value : throw new InvalidDataException("SGI Movie field exceeds managed limits.");
    }

    public void CheckCount(int count, int stride) {
      if (count < 0 || count > (data.Length - this.Position) / stride)
        throw new InvalidDataException("Truncated SGI Movie directory.");
    }

    public Dictionary<string, string> Table() {
      this.Take(4);
      var count = this.Int();
      this.Take(4);
      this.CheckCount(count, 20);
      var result = new Dictionary<string, string>(StringComparer.Ordinal);
      for (var i = 0; i < count; ++i) {
        var key = _Text(this.Take(16));
        var value = _Text(this.Take(this.Int()));
        result[key] = value;
      }
      return result;
    }
  }
}
