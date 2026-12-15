using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Usm;

/// <summary>Demultiplexes CRI Sofdec 2 chunks without decoding their elementary streams.</summary>
[FormatMimeType("video/x-usm")]
public sealed class UsmContainer : IVideoContainerReader<UsmContainer> {
  private readonly ReadOnlyMemory<byte> _data;
  private readonly UsmMask? _mask;
  private readonly Dictionary<(string Tag, byte Channel), _Track> _tracks = new();
  private readonly MediaStreamInfo[] _streams;
  private sealed class _Track {
    internal UsmUtf? Header;
    internal uint Rate;
    internal int Index = -1;
    internal bool SeenData;
    internal ReadOnlyMemory<byte> Private;
    internal HashSet<long> KeyFrames = [];
  }

  private UsmContainer(ReadOnlyMemory<byte> data, ulong? key = null) {
    this._data = data;
    this._mask = key is { } value ? new UsmMask(value) : null;
    if (MatchesSignature(data.Span) != true)
      throw new InvalidDataException("USM must start with CRID.");
    var first = UsmChunk.Read(data, 0);
    if (!first.Payload.IsEmpty)
      _ = new UsmUtf(first.Payload);
    var ordered = new List<(string Tag, byte Channel)>();
    for (var at = first.Next; at < data.Length;) {
      UsmChunk chunk;
      try {
        chunk = UsmChunk.Read(data, at);
      } catch (InvalidDataException) {
        // The lazy packet walk reports the damaged tail after yielding the complete prefix.
        break;
      }
      at = chunk.Next;
      if (chunk.Tag == "CRID")
        continue;
      if (!_Known(chunk.Tag)) {
        if (chunk.Type == 0)
          break;
        continue;
      }
      var key = (chunk.Tag, chunk.Channel);
      if (!this._tracks.TryGetValue(key, out var track))
        this._tracks.Add(key, track = new());
      if (chunk.Type == 1) {
        track.Header ??= new UsmUtf(chunk.Payload);
        if (track.Rate == 0)
          track.Rate = chunk.Rate;
      } else if (chunk.Type == 0 && !track.SeenData) {
        track.SeenData = true;
        if (chunk.Rate != 0)
          track.Rate = chunk.Rate;
        ordered.Add(key);
        if (chunk.Tag == "@SFA" && track.Header?.Number("audio_codec") == 2)
          track.Private = chunk.Payload;
      } else if (chunk.Type == 3 && chunk.Payload.Span.StartsWith("@UTF"u8)) {
        // Index frame numbers identify key frames; offsets are not trusted for random access.
        try {
          var table = new UsmUtf(chunk.Payload);
          if (table.Name == "VIDEO_SEEKINFO" && table.Count <= chunk.Payload.Length / 4)
            for (var i = 0; i < table.Count; ++i)
              if (table.Value("ofs_frmid", i) != null && table.Number("ofs_frmid", i) >= 0)
                track.KeyFrames.Add(table.Number("ofs_frmid", i));
        } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
          track.KeyFrames.Clear();
        }
      }
    }
    foreach (var (key, track) in this._tracks)
      if (!track.SeenData && track.Header != null)
        ordered.Add(key);
    this._streams = new MediaStreamInfo[ordered.Count];
    for (var i = 0; i < ordered.Count; ++i) {
      var key = ordered[i];
      var track = this._tracks[key];
      track.Index = i;
      this._streams[i] = _Describe(key.Tag, track);
    }
  }

  public static string PrimaryExtension => ".usm";
  public static string[] FileExtensions => [".usm"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("CRID"u8) ? true : null;
  public static UsmContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static UsmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }
  /// <summary>Open a stream with a caller-supplied mask key. This does not auto-detect encryption.</summary>
  public static UsmContainer FromBytes(byte[] data, ulong key) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, key);
  }

  public static UsmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(UsmContainer container) => container._streams;

  public static VideoMetadata Metadata(UsmContainer container) => new() {
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(UsmContainer container) {
    var data = container._data;
    var frameNumbers = new long[container._streams.Length];
    for (var at = 0; at < data.Length;) {
      var chunk = UsmChunk.Read(data, at);
      at = chunk.Next;
      if (chunk.Type != 0 || chunk.Tag == "CRID")
        continue;
      if (!container._tracks.TryGetValue((chunk.Tag, chunk.Channel), out var track) || track.Index < 0)
        throw new NotSupportedException($"USM stream '{chunk.Tag}' channel {chunk.Channel} is unsupported.");
      var number = frameNumbers[track.Index]++;
      if (number == 0 && !track.Private.IsEmpty)
        continue;
      long? timestamp = null;
      if (chunk.Rate != 0 && track.Rate != 0) {
        var ticks = (ulong)chunk.Time * track.Rate;
        if (ticks % chunk.Rate != 0)
          throw new NotSupportedException("USM packet clock changes to a rate not exactly representable in its stream time base.");
        if (ticks / chunk.Rate > long.MaxValue)
          throw new InvalidDataException("USM packet timestamp exceeds Int64.");
        timestamp = (long)(ticks / chunk.Rate);
      }
      var payload = chunk.Payload;
      if (container._mask is { } mask) {
        if (chunk.Tag is "@SFV" or "@ALP")
          payload = mask.Video(chunk.Payload, chunk.Padding);
        else if (chunk.Tag == "@SFA" && track.Header?.Number("audio_codec") == 2)
          payload = mask.Audio(chunk.Payload, chunk.Padding);
      }
      yield return new(track.Index, payload, timestamp, IsKeyFrame: track.KeyFrames.Contains(number));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(UsmContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  private static bool _Known(string tag) => tag is "@SFV" or "@SFA" or "@ALP" or "@SBT" or "@CUE";

  private static MediaStreamInfo _Describe(string tag, _Track track) {
    var header = track.Header;
    long Number(string name) => header?.Number(name) ?? 0;
    int Int(string name) => Number(name) is > 0 and <= int.MaxValue ? (int)Number(name) : 0;
    var kind = tag switch {
      "@SFV" or "@ALP" => MediaStreamKind.Video,
      "@SFA" => MediaStreamKind.Audio,
      "@SBT" => MediaStreamKind.Subtitle,
      _ => MediaStreamKind.Data,
    };
    var id = Number(kind == MediaStreamKind.Audio ? "audio_codec" : "mpeg_codec");
    var codec = (kind, id) switch {
      (MediaStreamKind.Video, 1) => "MPG1",
      (MediaStreamKind.Video, 5) => "H264",
      (MediaStreamKind.Video, 9) => "VP90",
      (MediaStreamKind.Audio, 2) => "ADX ",
      (MediaStreamKind.Audio, 4) => "HCA ",
      _ => tag,
    };
    var n = Int("framerate_n");
    var d = Int("framerate_d");
    return new() {
      Index = track.Index, Kind = kind, Codec = CodecTag.FromCharacters(codec),
      CodecId = codec == tag ? $"USM {tag} codec {id}" : null,
      Handler = CodecTag.FromCharacters(tag),
      Name = tag == "@ALP" ? "Alpha" : null,
      Width = Int("width"), Height = Int("height"),
      SampleRate = Int("sampling_rate"), Channels = Int("num_channels"),
      FrameRate = n > 0 && d > 0 ? new(n, d) : Rational.Unknown,
      TimeBase = track.Rate != 0 ? new(1, track.Rate) : Rational.Unknown,
      DeclaredFrameCount = Number("total_frames") is > 0 and var count ? count : null,
      CodecPrivateData = track.Private,
    };
  }
}
