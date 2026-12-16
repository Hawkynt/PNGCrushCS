using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.SegaFilm;

/// <summary>A Sega FILM / CPK (<c>.cpk</c>, <c>.cak</c>, <c>.film</c>) container carrying Cinepak or raw RGB24 video and optional PCM/ADX audio.</summary>
/// <remarks>
/// Chunk structure (<c>FILM</c>, <c>FDSC</c>, <c>STAB</c>), Sega Cinepak 2-byte extra frame header
/// handling, and sample table timestamps cross-checked against MultimediaWiki Sega FILM and FFmpeg's
/// LGPL-2.1-or-later <c>libavformat/segafilm.c</c> and <c>libavformat/segafilmenc.c</c>.
/// </remarks>
[FormatDetectionPriority(55)]
[FormatMimeType("video/x-sega-film")]
public sealed class SegaFilmContainer : IVideoContainerReader<SegaFilmContainer> {

  internal const uint TagFilm = 0x46494C4Du; // "FILM"
  internal const uint TagFdsc = 0x46445343u; // "FDSC"
  internal const uint TagStab = 0x53544142u; // "STAB"
  internal const uint TagCvid = 0x63766964u; // "cvid"
  internal const uint TagRaw = 0x72617720u;  // "raw "

  internal readonly record struct SampleEntry(int StreamIndex, int Offset, int Size, long Pts, long Duration, bool IsKeyFrame);

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly SampleEntry[] _samples;
  private readonly uint _videoTag;
  private readonly int _width;
  private readonly int _height;
  private readonly int _videoStreamIndex;

  private SegaFilmContainer(
    ReadOnlyMemory<byte> data,
    MediaStreamInfo[] streams,
    VideoMetadata metadata,
    SampleEntry[] samples,
    uint videoTag,
    int width,
    int height,
    int videoStreamIndex) {
    this.Data = data;
    this._streams = streams;
    this._metadata = metadata;
    this._samples = samples;
    this._videoTag = videoTag;
    this._width = width;
    this._height = height;
    this._videoStreamIndex = videoStreamIndex;
  }

  /// <summary>The raw Sega FILM / CPK bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".cpk";
  public static string[] FileExtensions => [".cpk", ".cak", ".film"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 20
       && BinaryPrimitives.ReadUInt32BigEndian(header[0..4]) == TagFilm
       && BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) == TagFdsc
      ? true
      : null;

  public static SegaFilmContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static SegaFilmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static SegaFilmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Sega FILM file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SegaFilmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(SegaFilmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var s in container._samples) {
      if (s.StreamIndex < 0)
        continue;

      var payload = container.Data.Slice(s.Offset, s.Size);
      if (s.StreamIndex == container._videoStreamIndex) {
        if (container._videoTag == TagCvid)
          payload = _StripSegaCinepakHeader(payload);
        else if (container._videoTag == TagRaw)
          payload = _Rgb24ToBiRgbBgr24(payload.Span, container._width, container._height);
      }

      yield return new(
        StreamIndex: s.StreamIndex,
        Data: payload,
        PresentationTimestamp: s.Pts,
        DecodeTimestamp: s.Pts,
        Duration: s.Duration > 0 ? s.Duration : null,
        IsKeyFrame: s.IsKeyFrame);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(SegaFilmContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var pkt in ReadPackets(container))
      if (pkt.StreamIndex == streamIndex)
        yield return pkt;
  }

  public static VideoMetadata Metadata(SegaFilmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  private static SegaFilmContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(span[0..4]) != TagFilm)
      throw new InvalidDataException("Data does not begin with a Sega FILM header.");

    var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(span[4..8]);
    var version = BinaryPrimitives.ReadUInt32BigEndian(span[8..12]);
    var fdscSize = version == 0 ? 20 : 32;
    if (16 + fdscSize + 16 > span.Length)
      throw new InvalidDataException("Truncated Sega FILM header.");

    var fdsc = span.Slice(16, fdscSize);
    if (BinaryPrimitives.ReadUInt32BigEndian(fdsc[0..4]) != TagFdsc)
      throw new InvalidDataException("Sega FILM header is missing its FDSC chunk.");

    var videoTag = BinaryPrimitives.ReadUInt32BigEndian(fdsc[8..12]);
    if (videoTag is 0x73656761u or 0x53454741u)
      throw new NotSupportedException(
        $"Sega CD Cinepak for Sega ('{(videoTag == 0x73656761u ? "sega" : "SEGA")}') is not supported: "
        + "its palette and packet syntax are not established to be compatible with Cinepak ('cvid').");
    var height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(fdsc[12..16]));
    var width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(fdsc[16..20]));

    var audioChannels = 0;
    var audioBits = 0;
    var audioCompression = 0;
    var audioSampleRate = 0;
    if (version == 0) {
      audioChannels = 1;
      audioBits = 8;
      audioSampleRate = 22050;
    } else {
      audioChannels = fdsc[21];
      audioBits = fdsc[22];
      audioCompression = fdsc[23];
      audioSampleRate = BinaryPrimitives.ReadUInt16BigEndian(fdsc[24..26]);
    }

    var stabOffset = 16 + fdscSize;
    var stab = span[stabOffset..];
    if (stab.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(stab[0..4]) != TagStab)
      throw new InvalidDataException("Sega FILM header is missing its STAB sample table.");

    var baseClock = BinaryPrimitives.ReadUInt32BigEndian(stab[8..12]);
    var sampleCount = BinaryPrimitives.ReadUInt32BigEndian(stab[12..16]);
    var tableBytes = (long)sampleCount * 16L;
    if (sampleCount > int.MaxValue / 16 || stabOffset + 16L + tableBytes > span.Length)
      throw new InvalidDataException("Truncated Sega FILM STAB sample table.");

    var streams = new List<MediaStreamInfo>();
    var streamMeta = new List<MediaStreamMetadata>();
    var videoIdx = -1;
    var audioIdx = -1;

    if (videoTag is TagCvid or TagRaw) {
      videoIdx = streams.Count;
      var codec = videoTag == TagCvid ? CodecTag.FromCharacters("cvid") : CodecTag.None;
      var privateData = videoTag == TagRaw ? _BuildTopDownBgr24Header(width, height) : ReadOnlyMemory<byte>.Empty;
      var tb = baseClock > 0 ? new Rational(1, baseClock) : new Rational(1, 15);
      streams.Add(new() {
        Index = videoIdx,
        Kind = MediaStreamKind.Video,
        Codec = codec,
        Handler = videoTag == TagRaw ? CodecTag.FromCharacters("DIB ") : codec,
        CodecId = videoTag == TagRaw ? "V_MS/VFW/FOURCC" : "cvid",
        Width = width,
        Height = height,
        BitsPerPixel = 24,
        TimeBase = tb,
        FrameRate = baseClock > 0 ? new Rational(baseClock, 1) : default,
        CodecPrivateData = privateData,
      });
      streamMeta.Add(new(videoIdx, MediaStreamKind.Video, codec));
    }

    if (audioChannels > 0 && audioSampleRate > 0 && (audioCompression == 2 || audioBits is 8 or 16)) {
      audioIdx = streams.Count;
      var audioTag = audioCompression == 2
        ? CodecTag.FromCharacters("ADX ")
        : CodecTag.FromCharacters(audioBits == 16 ? "P16B" : "P08S");
      streams.Add(new() {
        Index = audioIdx,
        Kind = MediaStreamKind.Audio,
        Codec = audioTag,
        SampleRate = audioSampleRate,
        Channels = audioChannels,
        BitsPerSample = audioBits,
        TimeBase = new Rational(1, audioSampleRate),
      });
      streamMeta.Add(new(audioIdx, MediaStreamKind.Audio, audioTag));
    }

    if (streams.Count == 0)
      throw new InvalidDataException("Sega FILM declares neither a recognised video stream nor an audio stream.");

    var samples = new SampleEntry[(int)sampleCount];
    var audioPts = 0L;
    var entryOff = stabOffset + 16;

    for (var i = 0; i < samples.Length; ++i) {
      var rec = span.Slice(entryOff + i * 16, 16);
      var relOff = BinaryPrimitives.ReadUInt32BigEndian(rec[0..4]);
      var size = BinaryPrimitives.ReadUInt32BigEndian(rec[4..8]);
      var info1 = BinaryPrimitives.ReadUInt32BigEndian(rec[8..12]);
      var info2 = BinaryPrimitives.ReadUInt32BigEndian(rec[12..16]);

      var absOff = (long)dataOffset + relOff;
      if (absOff < 0 || size > int.MaxValue || absOff + size > span.Length)
        throw new InvalidDataException($"Sega FILM sample {i} extends past end of file.");

      if (info1 == 0xFFFFFFFFu) {
        samples[i] = new(audioIdx, (int)absOff, (int)size, audioPts, 0, true);
        if (audioCompression == 2 && audioChannels > 0)
          audioPts += (long)size * 32 / (18 * audioChannels);
        else if (audioChannels > 0 && audioBits > 0)
          audioPts += (long)size / (audioChannels * (audioBits / 8));
      } else {
        var pts = info1 & 0x7FFFFFFFu;
        var isKey = (info1 & 0x80000000u) == 0;
        samples[i] = new(videoIdx, (int)absOff, (int)size, pts, info2, isKey);
      }
    }

    var meta = new VideoMetadata { Streams = streamMeta };
    return new(data, [.. streams], meta, samples, videoTag, width, height, videoIdx);
  }

  private static ReadOnlyMemory<byte> _StripSegaCinepakHeader(ReadOnlyMemory<byte> raw) {
    var s = raw.Span;
    if (s.Length < 12)
      return raw;

    var stated = (s[1] << 16) | (s[2] << 8) | s[3];
    if (stated == s.Length)
      return raw;

    // Modified CVID in FILM usually inserts two bytes after the frame header.
    // The Lemmings 3DO variant has a documented six-byte extension instead.
    // See FFmpeg cinepak_predecode_check and Codecs/Cinepak/SEGA-SPEC.md.
    var extra = s.Length >= 16 && s.Slice(10, 6).SequenceEqual(stackalloc byte[] { 0xFE, 0, 0, 6, 0, 0 }) ? 6 : 2;
    var standard = new byte[s.Length - extra];
    s[..10].CopyTo(standard);
    s[(10 + extra)..].CopyTo(standard.AsSpan(10));
    var newLen = standard.Length;
    standard[1] = (byte)(newLen >> 16);
    standard[2] = (byte)(newLen >> 8);
    standard[3] = (byte)newLen;
    return standard;
  }

  private static byte[] _BuildTopDownBgr24Header(int width, int height) {
    var bih = new byte[BitmapInfoHeader.StructSize];
    var stride = (width * 3 + 3) & ~3;
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: width,
      Height: -height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: 0,
      ImageSize: checked(stride * height),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(bih);
    return bih;
  }

  private static ReadOnlyMemory<byte> _Rgb24ToBiRgbBgr24(ReadOnlySpan<byte> rgb, int width, int height) {
    var srcRowBytes = checked(width * 3);
    if (rgb.Length < checked(srcRowBytes * height))
      throw new InvalidDataException("Truncated Sega FILM raw RGB24 frame.");

    var dstStride = (srcRowBytes + 3) & ~3;
    var bgr = new byte[checked(dstStride * height)];
    for (var y = 0; y < height; ++y) {
      var sRow = rgb.Slice(y * srcRowBytes, srcRowBytes);
      var dRow = bgr.AsSpan(y * dstStride, dstStride);
      for (var x = 0; x < width; ++x) {
        dRow[x * 3] = sRow[x * 3 + 2];
        dRow[x * 3 + 1] = sRow[x * 3 + 1];
        dRow[x * 3 + 2] = sRow[x * 3];
      }
    }

    return bgr;
  }
}
