using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Hvqm;

/// <summary>Reads Hudson HVQM2 1.0 and HVQM4 1.3/1.5 coded records without decoding them.</summary>
/// <remarks>See hvqm-container-spec.md for the two layouts, provenance and unsupported variants.</remarks>
[FormatMimeType("video/x-hvqm")]
public sealed class HvqmContainer : IVideoContainerReader<HvqmContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _gopLayout;
  private readonly int _start;
  private readonly uint _blocks;
  private readonly uint _videoCount;
  private readonly uint _audioCount;
  private readonly MediaStreamInfo[] _streams;
  private readonly byte _audioFormat;

  private HvqmContainer(ReadOnlyMemory<byte> data, bool gopLayout, int start, uint blocks,
    uint videoCount, uint audioCount, byte audioFormat, MediaStreamInfo[] streams) {
    this._data = data;
    this._gopLayout = gopLayout;
    this._start = start;
    this._blocks = blocks;
    this._videoCount = videoCount;
    this._audioCount = audioCount;
    this._audioFormat = audioFormat;
    this._streams = streams;
  }

  public static string PrimaryExtension => ".h4m";
  public static string[] FileExtensions => [".h4m", ".hvqm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..4].SequenceEqual("HVQM"u8) && header[4] is (byte)'2' or (byte)'3' or (byte)'4' ? true : null;

  public static HvqmContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static HvqmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static HvqmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HvqmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Array.AsReadOnly(container._streams);
  }

  public static VideoMetadata Metadata(HvqmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._streams;
    var metadata = new MediaStreamMetadata[streams.Length];
    for (var i = 0; i < streams.Length; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }

  private static HvqmContainer _Open(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < 16 || MatchesSignature(header) != true)
      throw new InvalidDataException("Missing Hudson HVQM version header.");

    var version = Encoding.ASCII.GetString(header[..9]);
    var gop = version is "HVQM4 1.3" or "HVQM4 1.5";
    if (!gop && version != "HVQM2 1.0")
      throw new NotSupportedException($"Hudson {version} container layout is not supported.");

    if (header.Length < (gop ? 68 : 60))
      throw new InvalidDataException($"Truncated {version} file header.");

    var start = gop ? _U32(header, 16) : 60u;
    if (start < (gop ? 68u : 60u) || start > data.Length)
      throw new InvalidDataException("Invalid HVQM first record offset.");

    var declaredEnd = gop ? (long)start + _U32(header, 20) : _U32(header, 16);
    if (declaredEnd < start || declaredEnd > data.Length)
      throw new InvalidDataException("Invalid HVQM declared file or body size.");

    var videoCount = _U32(header, 28);
    var audioCount = _U32(header, gop ? 32 : 48);
    var interval = _U32(header, gop ? 36 : 32);
    var width = _U16(header, gop ? 52 : 20);
    var height = _U16(header, gop ? 54 : 22);
    if (width == 0 || height == 0 || interval == 0)
      throw new InvalidDataException("Invalid HVQM video geometry or frame interval.");

    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters(gop ? "HVQ4" : "HVQ2"),
      CodecId = version,
      Width = width,
      Height = height,
      TimeBase = new(interval, 1000000),
      FrameRate = new(1000000, interval),
      DeclaredFrameCount = videoCount,
      CodecPrivateData = data.Slice(gop ? 56 : 24, 4),
      ContainerPrivateData = data[..(int)start],
    };

    var audioFormat = header[gop ? 62 : 44];
    MediaStreamInfo[] streams = [video];
    if (audioCount != 0) {
      var profile = header[gop ? 60 : 45];
      var bits = header[gop ? 61 : 46];
      var tracks = gop ? header[63] + 1 : 1;
      var standardIma = gop && profile == 2 && bits == 16 && audioFormat == 0;
      if (tracks > 1 && !standardIma)
        throw new NotSupportedException($"HVQM4 multiple audio tracks with profile {profile}, bits {bits} and flags 0x{audioFormat:X2} are not supported.");
      // Nintendo AFC profiles use the profile byte rather than a literal channel count.
      var channels = gop && profile is 4 or 5 ? 2 : profile;
      var sampleRate = _U32(header, gop ? 64 : 52);
      if (channels == 0 || sampleRate == 0 || sampleRate > int.MaxValue)
        throw new InvalidDataException("Invalid HVQM audio channel count or sample rate.");

      var (tag, name) = (gop, profile, audioFormat) switch {
        (true, 4, _) => ("AFC ", "HVQM4 Nintendo AFC"),
        (true, 5, _) => ("AFC4", "HVQM4 Nintendo AFC 4X"),
        (true, 2, 0) => ("H4AD", "HVQM4 IMA ADPCM"),
        (true, 2, 1) => ("H4PC", "HVQM4 PCM"),
        (true, 2, 4) => ("H4DP", "HVQM4 DPCM"),
        (false, _, 0) => ("H2PC", "HVQM2 PCM"),
        (false, _, 1) => ("H2AD", "HVQM2 IMA ADPCM"),
        _ => ("HVQA", $"HVQM audio profile {profile}, format 0x{audioFormat:X2}"),
      };
      streams = new MediaStreamInfo[tracks + 1];
      streams[0] = video;
      for (var track = 1; track <= tracks; ++track)
        streams[track] = new() {
          Index = track,
          Kind = MediaStreamKind.Audio,
          Codec = CodecTag.FromCharacters(tag),
          CodecId = name,
          Channels = channels,
          SampleRate = (int)sampleRate,
          BitsPerSample = bits,
          TimeBase = new(1, sampleRate),
          DeclaredFrameCount = audioCount,
          CodecPrivateData = data.Slice(gop ? 60 : 44, 4),
        };
    }

    return new(data[..(int)declaredEnd], gop, (int)start, gop ? _U32(header, 24) : 0, videoCount, audioCount, audioFormat, streams);
  }

  /// <summary>Walks complete records in storage order, retaining the two-byte record format separately.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(HvqmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._start;
    long video = 0, audio = 0, audioClock = 0;
    var audioClockKnown = true;
    uint blocks = 0;
    while (container._gopLayout ? blocks < container._blocks : at < data.Length) {
      var end = data.Length;
      var firstVideo = video;
      var firstAudio = audio;
      uint expectedVideo = 0, expectedAudio = 0;
      if (container._gopLayout) {
        if (end - at < 20)
          throw new InvalidDataException("Truncated HVQM4 GOP header.");
        var length = _U32(data.Span, at + 4);
        expectedVideo = _U32(data.Span, at + 8);
        expectedAudio = _U32(data.Span, at + 12);
        at += 20;
        if (length > end - at)
          throw new InvalidDataException("HVQM4 GOP extends beyond the file.");
        end = at + (int)length;
        ++blocks;
      }

      while (at < end) {
        if (end - at < 8)
          throw new InvalidDataException("Truncated HVQM record header.");
        var kind = _U16(data.Span, at);
        var format = _U16(data.Span, at + 2);
        var size = _U32(data.Span, at + 4);
        var privateData = data.Slice(at + 2, 2);
        at += 8;
        if (size > end - at || !container._gopLayout && (size & 3) != 0)
          throw new InvalidDataException("Invalid HVQM record body length.");
        var body = data.Slice(at, (int)size);
        at += (int)size;

        switch (kind) {
          case 1:
            long pts = video;
            if (container._gopLayout) {
              if (body.Length < 4)
                throw new InvalidDataException("Missing HVQM4 video display index.");
              var display = _U32(body.Span, 0);
              if (display >= expectedVideo)
                throw new InvalidDataException("HVQM4 display index is outside the GOP.");
              pts = firstVideo + display;
            }
            yield return new(0, body, pts, video++, 1,
              format == (container._gopLayout ? 0x10 : 0), ContainerPrivateData: privateData);
            break;

          case 0:
            if (container._streams.Length < 2)
              throw new InvalidDataException("HVQM audio record without an audio stream.");
            long? duration = null;
            var audioStream = container._streams[1];
            var standardIma = container._gopLayout && audioStream.CodecId == "HVQM4 IMA ADPCM" && audioStream.BitsPerSample == 16;
            if (container._gopLayout && format != 0xff00 &&
                audioStream.CodecId is "HVQM4 IMA ADPCM" or "HVQM4 PCM" or "HVQM4 DPCM") {
              if (body.Length < 4)
                throw new InvalidDataException("Missing HVQM4 audio sample count.");
              duration = _U32(body.Span, 0);
            } else if (!container._gopLayout && container._audioFormat == 1) {
              if (body.Length < 4)
                throw new InvalidDataException("Missing HVQM2 audio sample count.");
              duration = _U16(body.Span, 2);
            }
            ++audio;
            var timestamp = audioClockKnown ? (long?)audioClock : null;
            if (duration is { } count)
              audioClock += count;
            else
              audioClockKnown = false;
            var tracks = container._streams.Length - 1;
            var key = container._gopLayout ? !standardIma || format != 2 : format == 0;
            if (tracks == 1) {
              yield return new(1, body, duration.HasValue ? timestamp : null, duration.HasValue ? timestamp : null, duration,
                key, ContainerPrivateData: privateData);
              break;
            }

            // The common count is followed by one complete contiguous segment per stereo track.
            if (!standardIma || format is not (2 or 3) || duration is not { } samples)
              throw new NotSupportedException($"HVQM4 multiple audio tracks with record format 0x{format:X4} are not supported.");
            var trackBytes = samples + (format == 3 ? 6 : 0);
            if (samples == 0 || trackBytes * tracks != body.Length - 4L)
              throw new InvalidDataException("HVQM4 audio track partition does not match the sample count.");

            for (var track = 0; track < tracks; ++track) {
              // Preserve the single-track packet contract including the shared count. Allocation
              // is bounded by the validated body size, with only four duplicated bytes per track.
              var packet = new byte[4 + (int)trackBytes];
              body.Span[..4].CopyTo(packet);
              body.Span.Slice(4 + track * (int)trackBytes, (int)trackBytes).CopyTo(packet.AsSpan(4));
              yield return new(track + 1, packet, timestamp, timestamp, duration, key, ContainerPrivateData: privateData);
            }
            break;

          default:
            throw new InvalidDataException($"Unknown HVQM record media type 0x{kind:X4}.");
        }
      }

      if (container._gopLayout && (video - firstVideo != expectedVideo || audio - firstAudio != expectedAudio))
        throw new InvalidDataException("HVQM4 GOP record counts do not match its header.");
    }

    if (video != container._videoCount || audio != container._audioCount)
      throw new InvalidDataException("HVQM record counts do not match the file header.");
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
  private static uint _U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
}
