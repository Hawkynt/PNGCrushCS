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
  private readonly UsmMaskLayout _maskLayout;
  private readonly Dictionary<(string Tag, byte Channel), _Track> _tracks = new();
  private readonly MediaStreamInfo[] _streams;
  private sealed class _Track {
    internal UsmUtf? Header;
    internal uint Rate;
    internal int Index = -1;
    internal bool SeenData;
    internal ReadOnlyMemory<byte> Private;
    internal Dictionary<long, int> IndexCandidates = new();
    internal Dictionary<long, int> KeyFrames = new();
    internal bool IsMpeg2;
  }

  private UsmContainer(ReadOnlyMemory<byte> data, ulong? maskKey = null, UsmMaskLayout maskLayout = UsmMaskLayout.CommonAligned) {
    this._data = data;
    if (!Enum.IsDefined(maskLayout))
      throw new ArgumentOutOfRangeException(nameof(maskLayout));
    this._maskLayout = maskLayout;
    this._mask = maskKey is { } value ? new UsmMask(value) : null;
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
      if ((chunk.Type is 0 or 1) && !ordered.Contains(key))
        ordered.Add(key);
      if (chunk.Type == 1) {
        track.Header ??= new UsmUtf(chunk.Payload);
        if (track.Rate == 0)
          track.Rate = chunk.Rate;
      } else if (chunk.Type == 0 && !track.SeenData) {
        track.SeenData = true;
        if (chunk.Rate != 0)
          track.Rate = chunk.Rate;
        if (chunk.Tag == "@SFA" && track.Header?.Number("audio_codec") == 2)
          track.Private = chunk.Payload;
        if ((chunk.Tag is "@SFV" or "@ALP") && track.Header?.Number("mpeg_codec") == 1)
          track.IsMpeg2 = _HasSequenceExtension(chunk.Payload.Span);
      } else if (chunk.Type == 3 && chunk.Payload.Span.StartsWith("@UTF"u8)) {
        // Keep only numeric index candidates, then validate them against actual packet boundaries.
        try {
          var table = new UsmUtf(chunk.Payload);
          if (table.Name == "VIDEO_SEEKINFO" && table.Count <= chunk.Payload.Length / 4)
            for (var i = 0; i < table.Count; ++i)
              if (table.Value("ofs_frmid", i) != null && table.Number("ofs_frmid", i) is >= 0 and var frame
                  && table.Number("ofs_byte", i) is > 0 and <= int.MaxValue and var offset)
                track.IndexCandidates.TryAdd(frame, (int)offset);
        } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
          track.IndexCandidates.Clear();
        }
      }
    }
    this._ValidateIndex();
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

  /// <summary>Open a masked stream with explicit byte-coverage semantics.</summary>
  public static UsmContainer FromBytes(byte[] data, ulong key, UsmMaskLayout layout) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, key, layout);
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
      yield return container._Packet(track, chunk, number);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(UsmContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  /// <summary>Walks raw directory, header, end-marker and metadata payloads in file order.</summary>
  public IEnumerable<(string Tag, byte Channel, byte PayloadType, ReadOnlyMemory<byte> Payload)> ReadMetadataChunks() {
    for (var at = 0; at < this._data.Length;) {
      var chunk = UsmChunk.Read(this._data, at);
      at = chunk.Next;
      if (chunk.Tag == "CRID" || chunk.Type != 0)
        yield return (chunk.Tag, chunk.Channel, chunk.Type, chunk.Payload);
    }
  }

  /// <summary>Returns a key frame by its validated on-disk stream index and zero-based frame number.</summary>
  public CodedPacket ReadKeyFrame(int streamIndex, long frameNumber) {
    foreach (var track in this._tracks.Values)
      if (track.Index == streamIndex && track.KeyFrames.TryGetValue(frameNumber, out var offset))
        return this._Packet(track, UsmChunk.Read(this._data, offset), frameNumber);
    throw new ArgumentOutOfRangeException(nameof(frameNumber), "USM has no validated key-frame index entry for that stream and frame.");
  }

  private CodedPacket _Packet(_Track track, UsmChunk chunk, long number) {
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
    if (this._mask is { } mask) {
      if (chunk.Tag is "@SFV" or "@ALP")
        payload = mask.Video(chunk.Payload, chunk.StoredPayload, this._maskLayout);
      else if (chunk.Tag == "@SFA" && track.Header?.Number("audio_codec") == 2)
        payload = mask.Audio(chunk.Payload, chunk.StoredPayload, this._maskLayout);
    }
    return new(track.Index, payload, timestamp, IsKeyFrame: track.KeyFrames.ContainsKey(number));
  }

  private void _ValidateIndex() {
    if (!this._tracks.Values.Any(t => t.IndexCandidates.Count != 0))
      return;
    var counts = new Dictionary<(string Tag, byte Channel), long>();
    for (var at = 0; at < this._data.Length;) {
      UsmChunk chunk;
      try {
        chunk = UsmChunk.Read(this._data, at);
      } catch (InvalidDataException) {
        break;
      }
      var offset = at;
      at = chunk.Next;
      if (chunk.Type != 0 || !this._tracks.TryGetValue((chunk.Tag, chunk.Channel), out var track))
        continue;
      var id = (chunk.Tag, chunk.Channel);
      var ordinal = counts.GetValueOrDefault(id);
      counts[id] = ordinal + 1;
      if (track.IndexCandidates.TryGetValue(ordinal, out var expected) && expected == offset)
        track.KeyFrames.TryAdd(ordinal, offset);
    }
    foreach (var track in this._tracks.Values)
      track.IndexCandidates.Clear();
  }

  private static bool _HasSequenceExtension(ReadOnlySpan<byte> payload) {
    // ISO/IEC 13818-2: sequence_extension follows a sequence header and has extension ID 1.
    var sequence = payload.IndexOf("\0\0\x01"u8);
    // Locate the actual sequence start rather than a picture or other start code.
    while (sequence >= 0 && sequence + 3 < payload.Length && payload[sequence + 3] != 0xB3) {
      var next = payload[(sequence + 3)..].IndexOf("\0\0\x01"u8);
      sequence = next < 0 ? -1 : sequence + 3 + next;
    }
    if (sequence < 0 || sequence + 3 >= payload.Length)
      return false;
    for (var i = sequence + 4; i <= payload.Length - 5; ++i) {
      if (payload[i] != 0 || payload[i + 1] != 0 || payload[i + 2] != 1)
        continue;
      if (payload[i + 3] == 0x00)
        return false;
      if (payload[i + 3] == 0xB5 && (payload[i + 4] >> 4) == 1)
        return true;
    }
    return false;
  }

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
      (MediaStreamKind.Video, 1) => track.IsMpeg2 ? "MPG2" : "MPG1",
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
