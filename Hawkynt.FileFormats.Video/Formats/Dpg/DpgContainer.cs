using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MpegVideo;

namespace FileFormat.Dpg;

/// <summary>A frame number and an offset relative to the MPEG-1 video section.</summary>
public readonly record struct DpgGopEntry(int Frame, int Offset);

/// <summary>MoonShell DPG0–DPG4: separate MPEG-1 video and audio elementary streams.</summary>
[FormatMimeType("video/x-dpg")]
public sealed class DpgContainer : IVideoContainerReader<DpgContainer> {

  internal const int ThumbnailLength = 256 * 192 * 2;
  internal const string ThumbnailMime = "application/x-dpg-rgb15";
  internal const string VersionKeyword = "DPG.Version";
  internal const string PixelKeyword = "DPG.PixelFormat";

  private readonly MediaStreamInfo[] _streams;
  private readonly ReadOnlyMemory<byte> _audio;
  private readonly ReadOnlyMemory<byte> _video;
  private readonly int _audioSelector;
  private readonly bool _audioFirst;

  private DpgContainer(int version, int pixelFormat, ReadOnlyMemory<byte> thumbnail,
    ReadOnlyMemory<byte> audio, ReadOnlyMemory<byte> video, int audioSelector, bool audioFirst,
    MediaStreamInfo[] streams, IReadOnlyList<DpgGopEntry> index) {
    this.Version = version;
    this.PixelFormat = pixelFormat;
    this.Thumbnail = thumbnail;
    this._audio = audio;
    this._video = video;
    this._audioSelector = audioSelector;
    this._audioFirst = audioFirst;
    this._streams = streams;
    this.GopIndex = index;
  }

  public int Version { get; }
  public int PixelFormat { get; }
  public ReadOnlyMemory<byte> Thumbnail { get; }
  public IReadOnlyList<DpgGopEntry> GopIndex { get; }

  public static string PrimaryExtension => ".dpg";
  public static string[] FileExtensions => [".dpg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..3].SequenceEqual("DPG"u8) && header[3] is >= (byte)'0' and <= (byte)'4'
      ? true : null;

  public static DpgContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static DpgContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static DpgContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DpgContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(DpgContainer container) {
    if (container._audioFirst)
      foreach (var packet in container._ReadAudio())
        yield return packet;

    foreach (var packet in container._ReadVideo(0, 0))
      yield return packet;

    if (!container._audioFirst)
      foreach (var packet in container._ReadAudio())
        yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(DpgContainer container, int streamIndex)
    => streamIndex switch { 0 => container._ReadVideo(0, 0), 1 => container._ReadAudio(), _ => [] };

  /// <summary>Finds the last indexed GOP at or before a frame. Without an index, starts at zero.</summary>
  public DpgGopEntry FindSeekPoint(int frame) {
    ArgumentOutOfRangeException.ThrowIfNegative(frame);
    var low = 0;
    var high = this.GopIndex.Count;
    while (low < high) {
      var middle = low + (high - low) / 2;
      if (this.GopIndex[middle].Frame <= frame)
        low = middle + 1;
      else
        high = middle;
    }

    return low == 0 ? new(0, 0) : this.GopIndex[low - 1];
  }

  /// <summary>Walks coded video from the indexed GOP at or before a frame. A decoder starting
  /// at a bare GOP header needs its prior MPEG sequence configuration.</summary>
  public IEnumerable<CodedPacket> ReadVideoPacketsFromFrame(int frame) {
    var point = this.FindSeekPoint(frame);
    return this._ReadVideo(point.Offset, point.Frame);
  }

  public byte[] DecodeThumbnailRgb24() {
    var pixels = new byte[this.Thumbnail.Length / 2 * 3];
    for (var i = 0; i < this.Thumbnail.Length / 2; ++i) {
      var word = BinaryPrimitives.ReadUInt16LittleEndian(this.Thumbnail.Span[(i * 2)..]);
      pixels[i * 3] = _Expand5(word & 31);
      pixels[i * 3 + 1] = _Expand5((word >> 5) & 31);
      pixels[i * 3 + 2] = _Expand5((word >> 10) & 31);
    }

    return pixels;
  }

  private static byte _Expand5(int channel) => (byte)((channel << 3) | (channel >> 2));

  public static VideoMetadata Metadata(DpgContainer container) => new() {
    Duration = container._streams[0].TimeBase.Scale(container._streams[0].DeclaredFrameCount ?? 0),
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
    TextEntries = [
      new(VersionKeyword, container.Version.ToString(CultureInfo.InvariantCulture)),
      new(PixelKeyword, container.PixelFormat.ToString(CultureInfo.InvariantCulture)),
    ],
    CoverArt = container.Thumbnail.IsEmpty ? [] : [new(container.Thumbnail.ToArray(), ThumbnailMime, Kind: "thumbnail")],
  };

  private IEnumerable<CodedPacket> _ReadVideo(int offset, long ordinal) {
    foreach (var packet in MpegVideoReader.Split(this._video[offset..])) {
      // MPEG coded order is not presentation order when B pictures are present.
      yield return packet with { DecodeTimestamp = ordinal++, Duration = 1 };
    }
  }

  private IEnumerable<CodedPacket> _ReadAudio() {
    if (this._audio.IsEmpty)
      yield break;

    if (this._audioSelector != 0) {
      yield return new(1, this._audio);
      yield break;
    }

    var at = 0;
    var samples = 0L;
    while (at < this._audio.Length) {
      var length = _Mp2FrameLength(this._audio[at..]);
      if (length > this._audio.Length - at)
        throw new InvalidDataException("Truncated DPG MP2 audio frame.");

      yield return new(1, this._audio.Slice(at, length), samples, samples, 1152, true);
      at += length;
      samples += 1152;
    }
  }

  // ISO/IEC 11172-3 and 13818-3 Layer II: 1152 samples per frame, 144*bitrate/rate bytes plus padding.
  private static int _Mp2FrameLength(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < 4 || span[0] != 0xFF || (span[1] & 0xE6) != 0xE4)
      throw new InvalidDataException("Invalid DPG MPEG Layer II audio header.");

    var version = (span[1] >> 3) & 3;
    var bitrateIndex = span[2] >> 4;
    var rateIndex = (span[2] >> 2) & 3;
    if (version is not (2 or 3) || bitrateIndex is 0 or 15 || rateIndex == 3)
      throw new InvalidDataException("Unsupported or invalid DPG MP2 audio frame (MPEG version, free bitrate or sample rate).");

    ReadOnlySpan<int> mpeg1 = [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
    ReadOnlySpan<int> mpeg2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    ReadOnlySpan<int> rates = [44100, 48000, 32000];
    var rate = rates[rateIndex] / (version == 3 ? 1 : 2);
    var bitrate = (version == 3 ? mpeg1 : mpeg2)[bitrateIndex];
    return 144000 * bitrate / rate + ((span[2] >> 1) & 1);
  }

  private static DpgContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < 36 || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid or truncated MoonShell DPG header.");

    var version = span[3] - '0';
    var frames = _Read(span, 4);
    var fps = _Read(span, 8);
    var sampleRate = _Read(span, 12);
    var selector = _Read(span, 16);
    var audioAt = _Read(span, 20);
    var audioSize = _Read(span, 24);
    var videoAt = _Read(span, 28);
    var videoSize = _Read(span, 32);
    var first = audioSize == 0 ? videoAt : Math.Min(audioAt, videoAt);
    var headerLength = version switch { 0 => 36, 1 => first == 36 ? 36 : 40, 4 => 52 + ThumbnailLength, _ => 48 };
    if (span.Length < headerLength || frames <= 0 || fps <= 0 || videoSize < 12)
      throw new InvalidDataException("Invalid DPG header size, picture count, frame rate or video length.");

    var pixel = version switch { 0 => 3, 1 => headerLength == 36 ? 3 : _Read(span, 36), _ => _Read(span, 44) };
    if (pixel is < 0 or > 3)
      throw new InvalidDataException("Unknown DPG RGB pixel selector.");

    if (version == 4 && !span.Slice(48, 4).SequenceEqual("THM0"u8))
      throw new InvalidDataException("DPG4 thumbnail marker THM0 is missing.");

    var video = _Section(data, videoAt, videoSize, headerLength, "video");
    var audio = _Section(data, audioAt, audioSize, headerLength, "audio");
    if (_Overlap(audioAt, audioSize, videoAt, videoSize))
      throw new InvalidDataException("DPG audio and video sections overlap.");

    if (!video.Span[..4].SequenceEqual(new byte[] { 0, 0, 1, 0xB3 }) || MpegVideoReader.CarriesSequenceExtension(video))
      throw new InvalidDataException("DPG video must start with an MPEG-1 sequence header.");

    var width = (video.Span[4] << 4) | (video.Span[5] >> 4);
    var height = ((video.Span[5] & 15) << 8) | video.Span[6];
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("Invalid DPG video dimensions.");

    var entries = new List<DpgGopEntry>();
    if (version >= 2) {
      var indexAt = _Read(span, 36);
      var indexSize = _Read(span, 40);
      var index = _Section(data, indexAt, indexSize, headerLength, "GOP index").Span;
      if (indexSize % 8 != 0 || _Overlap(indexAt, indexSize, audioAt, audioSize) || _Overlap(indexAt, indexSize, videoAt, videoSize))
        throw new InvalidDataException("Invalid or overlapping DPG GOP index.");

      var lastFrame = -1;
      var lastOffset = -1;
      for (var i = 0; i < index.Length; i += 8) {
        var frame = _Read(index, i);
        var offset = _Read(index, i + 4);
        if (frame <= lastFrame || frame >= frames || offset <= lastOffset || offset > video.Length - 4
            || !video.Span.Slice(offset, 3).SequenceEqual(new byte[] { 0, 0, 1 })
            || video.Span[offset + 3] is not (0xB8 or 0xB3 or 0x00))
          throw new InvalidDataException("Invalid DPG GOP index entry.");

        entries.Add(new(frame, offset));
        lastFrame = frame;
        lastOffset = offset;
      }
    }

    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG1"),
        Width = width, Height = height, FrameRate = new(fps, 256), TimeBase = new(256, fps),
        DeclaredFrameCount = frames, BitsPerPixel = 15 + pixel * 3,
      },
    };

    if (!audio.IsEmpty) {
      if (sampleRate <= 0)
        throw new InvalidDataException("Invalid DPG audio sample rate.");

      var codec = selector switch {
        0 => "mpga", 1 or 2 => "GSM ", 3 => "vrbs",
        _ => null,
      };
      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio,
        Codec = codec == null ? CodecTag.None : CodecTag.FromCharacters(codec),
        CodecId = codec == null ? $"DPG audio selector {selector}" : null,
        SampleRate = sampleRate,
        Channels = selector switch { 0 => audio.Length >= 4 && (audio.Span[3] >> 6) == 3 ? 1 : 2, 1 => 1, 2 or 3 => 2, _ => 0 },
        TimeBase = new(1, sampleRate),
      });
    }

    return new(version, pixel, version == 4 ? data.Slice(52, ThumbnailLength) : default, audio, video,
      selector, audioAt <= videoAt, [.. streams], entries.AsReadOnly());
  }

  private static int _Read(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

  private static ReadOnlyMemory<byte> _Section(ReadOnlyMemory<byte> data, int offset, int size, int headerLength, string name) {
    if (size == 0 && offset == 0)
      return default;
    if (size < 0 || offset < headerLength || offset > data.Length || size > data.Length - offset)
      throw new InvalidDataException($"Invalid or truncated DPG {name} section.");
    return data.Slice(offset, size);
  }

  private static bool _Overlap(int a, int aSize, int b, int bSize)
    => aSize > 0 && bSize > 0 && (long)a + aSize > b && (long)b + bSize > a;
}
