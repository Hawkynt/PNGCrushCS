using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Xmv;

/// <summary>Microsoft Xbox XMV movies: one WMV2 video stream and any number of WAVE-tagged audio tracks.</summary>
/// <remarks>
/// Wire layout converted from FFmpeg's <c>libavformat/xmv.c</c> (LGPL-2.1-or-later, Sven Hesse and
/// Matthew Hoops); see <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c> and <c>SPEC.md</c>. The pictures are plain
/// Windows Media Video 8 stored as little-endian 32-bit words, so each one comes out with its words
/// turned back into WMV2's byte order, and the container's own four-byte description of the coding
/// tools is rewritten into the extension header a WMV2 decoder reads. Audio packets are exposed as
/// they are stored: Xbox IMA ADPCM (WAVE tag <c>0x0069</c>), PCM (<c>0x0001</c>) or whatever tag the
/// track states.
/// </remarks>
[FormatMimeType("video/x-xmv")]
public sealed class XmvContainer : IVideoContainerReader<XmvContainer> {

  internal const int MinimumHeaderSize = 36;
  internal const int TrackDescriptorSize = 12;
  internal const int AdpcmBlockAlign = 36;
  internal const ushort WaveAdpcmXbox = 0x0069;
  internal const ushort WavePcm = 0x0001;

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("WMV2");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly _Track[] _tracks;
  private readonly int _firstPacketAt;
  private readonly uint _firstPacketSize;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly uint _duration;

  private readonly record struct _Track(ushort Compression, ushort Channels, int SampleRate, ushort BitsPerSample, ushort Flags);

  private XmvContainer(ReadOnlyMemory<byte> data, _Track[] tracks, int firstPacketAt, uint firstPacketSize, MediaStreamInfo[] streams, uint duration) {
    this._data = data;
    this._tracks = tracks;
    this._firstPacketAt = firstPacketAt;
    this._firstPacketSize = firstPacketSize;
    this._streams = Array.AsReadOnly(streams);
    this._duration = duration;
  }

  public static string PrimaryExtension => ".xmv";

  /// <summary>Games also ship XMV under <c>.fmv</c> and <c>.pss</c>; the signature, not the name, decides.</summary>
  public static string[] FileExtensions => [".xmv", ".fmv", ".pss"];

  /// <summary><c>xobX</c> at byte 12 and a file version of 1 to 4 at byte 16, as FFmpeg probes it.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= MinimumHeaderSize
       && header.Slice(12, 4).SequenceEqual("xobX"u8)
       && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) is >= 1 and <= 4
      ? true
      : null;

  public static XmvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static XmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static XmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(XmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(XmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Streams = container._streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
      Duration = container._duration == 0 ? null : TimeSpan.FromMilliseconds(container._duration),
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(XmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container, null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(XmvContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return (uint)streamIndex < (uint)container._streams.Count ? _Walk(container, streamIndex) : [];
  }

  /// <summary>Rewrites XMV's four-byte coding-tool word into the 32-bit WMV2 extension header, big-endian.</summary>
  /// <remarks>
  /// XMV keeps the six tool flags and the slice count in the low nine bits; WMV2 states them in bits 15
  /// to 7 behind a frame rate and a bit rate, which XMV does not carry and which are left nought.
  /// </remarks>
  internal static byte[] ToWmv2Extension(uint tools) {
    var flags = tools & 0x3F;
    var slices = (tools >> 6) & 7;
    var word = (_ReverseBits6(flags) << 10) | (slices << 7);
    var extension = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(extension, word);
    return extension;
  }

  /// <summary>The inverse of <see cref="ToWmv2Extension"/>: a WMV2 extension header as XMV's coding-tool word.</summary>
  internal static uint FromWmv2Extension(ReadOnlySpan<byte> extension) {
    var word = BinaryPrimitives.ReadUInt32BigEndian(extension);
    return _ReverseBits6((word >> 10) & 0x3F) | (((word >> 7) & 7) << 6);
  }

  // The quarter-sample flag is XMV's lowest bit and WMV2's highest of the six, and so on down.
  private static uint _ReverseBits6(uint value) {
    var result = 0u;
    for (var i = 0; i < 6; ++i)
      result |= ((value >> i) & 1) << (5 - i);
    return result;
  }

  /// <summary>Turns each little-endian 32-bit word around; XMV stores WMV2's bitstream that way.</summary>
  internal static void SwapWords(Span<byte> data) {
    for (var at = 0; at + 4 <= data.Length; at += 4)
      BinaryPrimitives.WriteUInt32BigEndian(data[at..], BinaryPrimitives.ReadUInt32LittleEndian(data[at..]));
  }

  private static XmvContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < MinimumHeaderSize)
      throw new InvalidDataException($"An XMV header is at least {MinimumHeaderSize} bytes; the file has {span.Length}.");
    if (MatchesSignature(span) != true)
      throw new InvalidDataException("The file has no XMV signature: 'xobX' at byte 12 and a version of 1 to 4 at byte 16.");

    var thisPacketSize = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
    var width = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
    var duration = BinaryPrimitives.ReadUInt32LittleEndian(span[28..]);
    var trackCount = BinaryPrimitives.ReadUInt16LittleEndian(span[32..]);
    if (width is 0 or > 0x10000 || height is 0 or > 0x10000)
      throw new InvalidDataException($"XMV states a picture size of {width}x{height}.");

    var firstPacketAt = MinimumHeaderSize + trackCount * TrackDescriptorSize;
    if (firstPacketAt > span.Length)
      throw new InvalidDataException($"XMV declares {trackCount} audio tracks, whose descriptors run past the end of the file.");

    var tracks = new _Track[trackCount];
    for (var i = 0; i < tracks.Length; ++i) {
      var descriptor = span.Slice(MinimumHeaderSize + i * TrackDescriptorSize, TrackDescriptorSize);
      var track = new _Track(
        BinaryPrimitives.ReadUInt16LittleEndian(descriptor),
        BinaryPrimitives.ReadUInt16LittleEndian(descriptor[2..]),
        BinaryPrimitives.ReadInt32LittleEndian(descriptor[4..]),
        BinaryPrimitives.ReadUInt16LittleEndian(descriptor[8..]),
        BinaryPrimitives.ReadUInt16LittleEndian(descriptor[10..]));
      if (track.Channels == 0 || track.SampleRate <= 0 || track.Channels >= ushort.MaxValue / AdpcmBlockAlign)
        throw new InvalidDataException(
          $"XMV audio track {i} states {track.Channels} channel(s) at {track.SampleRate} Hz.");
      tracks[i] = track;
    }

    if (thisPacketSize < firstPacketAt)
      throw new InvalidDataException($"XMV's first packet would end at byte {thisPacketSize}, inside the {firstPacketAt}-byte header.");
    var firstPacketSize = thisPacketSize - (uint)firstPacketAt;

    var streams = new MediaStreamInfo[trackCount + 1];
    streams[0] = new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      Width = (int)width,
      Height = (int)height,
      TimeBase = new(1, 1000),
      BitsPerPixel = 24,
      CodecPrivateData = _Description((int)width, (int)height, _FirstExtension(data, tracks.Length, firstPacketAt, firstPacketSize)),
    };
    for (var i = 0; i < tracks.Length; ++i)
      streams[i + 1] = _Audio(tracks[i], i + 1);

    return new(data, tracks, firstPacketAt, firstPacketSize, streams, duration);
  }

  /// <summary>
  /// The video as AVI and Matroska describe WMV2: a <c>BITMAPINFOHEADER</c> with the extension header
  /// after it, counted in its size, so the stream can be carried across as it is.
  /// </summary>
  private static byte[] _Description(int width, int height, byte[] extension) {
    var format = new byte[BitmapInfoHeader.StructSize + extension.Length];
    new BitmapInfoHeader(
      HeaderSize: format.Length,
      Width: width,
      Height: height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)VideoCodec.Value),
      ImageSize: 0,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(format);
    extension.CopyTo(format, BitmapInfoHeader.StructSize);
    return format;
  }

  private static MediaStreamInfo _Audio(_Track track, int index) {
    var pcm = track.Compression == WavePcm;
    var blockAlign = pcm ? Math.Max(1, track.Channels * track.BitsPerSample / 8) : AdpcmBlockAlign * track.Channels;
    var averageBytes = track.Compression == WaveAdpcmXbox
      ? (long)track.SampleRate * blockAlign / 64
      : (long)track.SampleRate * track.Channels * track.BitsPerSample / 8;

    // The descriptor's fields as the WAVEFORMATEX they are, so the track can be carried into a
    // container that describes sound that way.
    var format = new byte[18];
    BinaryPrimitives.WriteUInt16LittleEndian(format, track.Compression);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), track.Channels);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), track.SampleRate);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(8), (uint)Math.Min(averageBytes, uint.MaxValue));
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), (ushort)Math.Min(blockAlign, ushort.MaxValue));
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), track.BitsPerSample);

    return new() {
      Index = index,
      Kind = MediaStreamKind.Audio,
      Codec = new(track.Compression),
      CodecId = track.Compression switch {
        WaveAdpcmXbox => "adpcm_ima_xbox",
        WavePcm when track.BitsPerSample == 16 => "A_PCM/INT/LIT",
        _ => null,
      },
      SampleRate = track.SampleRate,
      Channels = track.Channels,
      BitsPerSample = track.BitsPerSample,
      TimeBase = new(1, track.SampleRate),
      CodecPrivateData = format,
      Name = (track.Flags & 7) switch {
        1 => "5.1 front left/right",
        2 => "5.1 front centre/low frequency",
        4 => "5.1 rear left/right",
        _ => null,
      },
    };
  }

  /// <summary>One packet's header, with the offsets of its video and audio data worked out.</summary>
  private sealed class _Packet {
    internal uint NextSize;
    internal int FrameCount;
    internal bool AudioOnly;
    internal long VideoAt;
    internal uint VideoSize;
    internal uint? Tools;
    internal long[] AudioAt = [];
    internal uint[] AudioSize = [];
    internal uint[] AudioSlice = [];
  }

  private static _Packet _ReadPacket(ReadOnlySpan<byte> span, long at, uint size, _Track[] tracks) {
    var headerSize = 12 + 4 * tracks.Length;
    if (size < headerSize)
      throw new InvalidDataException($"The XMV packet at byte {at} states {size} bytes, less than its {headerSize}-byte header.");
    if (at > span.Length - headerSize)
      throw new InvalidDataException($"The XMV packet header at byte {at} runs past the end of the file.");

    var header = span.Slice((int)at, headerSize);
    var video = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    var packet = new _Packet {
      NextSize = BinaryPrimitives.ReadUInt32LittleEndian(header),
      FrameCount = (int)((video >> 23) & 0xFF),
      AudioSize = new uint[tracks.Length],
      AudioSlice = new uint[tracks.Length],
      AudioAt = new long[tracks.Length],
    };

    // The stated video size counts four bytes too many for every audio track; FFmpeg takes them off
    // the video, whose padding can spare them, and the audio then lines up.
    var videoSize = (long)(video & 0x7FFFFF) - 4L * tracks.Length;
    if (videoSize < 0)
      throw new InvalidDataException($"The XMV packet at byte {at} states less video than its audio tracks' overhead.");

    if (packet.FrameCount == 0) {
      packet.FrameCount = 1;
      packet.AudioOnly = tracks.Length > 0;
    }

    for (var i = 0; i < tracks.Length; ++i) {
      var audio = BinaryPrimitives.ReadUInt32LittleEndian(header[(12 + 4 * i)..]) & 0x7FFFFF;
      // A track stated empty after the first repeats the previous track's size, as FFmpeg reads it.
      if (audio == 0 && i != 0)
        audio = packet.AudioSize[i - 1];
      packet.AudioSize[i] = audio;
      var slice = audio / (uint)packet.FrameCount;
      var blockAlign = (uint)(AdpcmBlockAlign * tracks[i].Channels);
      packet.AudioSlice[i] = slice - slice % blockAlign;
    }

    var dataAt = at + headerSize;
    packet.VideoAt = dataAt;
    var audioAt = dataAt + videoSize;
    for (var i = 0; i < tracks.Length; ++i) {
      packet.AudioAt[i] = audioAt;
      audioAt += packet.AudioSize[i];
    }

    if (videoSize > 0 && (video & 0x80000000) != 0) {
      if (videoSize < 4 || dataAt > span.Length - 4)
        throw new InvalidDataException($"The XMV packet at byte {at} has no room for the coding-tool word it announces.");
      packet.Tools = BinaryPrimitives.ReadUInt32LittleEndian(span[(int)dataAt..]);
      videoSize -= 4;
      packet.VideoAt += 4;
    }

    packet.VideoSize = (uint)videoSize;
    return packet;
  }

  private static byte[] _FirstExtension(ReadOnlyMemory<byte> data, int trackCount, int firstPacketAt, uint firstPacketSize) {
    var tracks = new _Track[trackCount];
    for (var i = 0; i < trackCount; ++i)
      tracks[i] = new(0, 1, 1, 0, 0);

    long at = firstPacketAt;
    var size = firstPacketSize;
    while (size != 0 && at <= data.Length - (12 + 4 * trackCount)) {
      _Packet packet;
      try {
        packet = _ReadPacket(data.Span, at, size, tracks);
      } catch (InvalidDataException) {
        break;
      }

      if (packet.Tools is { } tools)
        return ToWmv2Extension(tools);
      at += size;
      size = packet.NextSize;
    }

    return [];
  }

  private static IEnumerable<CodedPacket> _Walk(XmvContainer container, int? only) {
    var data = container._data;
    var tracks = container._tracks;
    var samples = new long[tracks.Length];
    long pts = 0;
    long at = container._firstPacketAt;
    var size = container._firstPacketSize;

    while (size != 0) {
      if (at >= data.Length)
        yield break; // The chain names a packet beyond the end: the file was cut at a packet boundary.

      var packet = _ReadPacket(data.Span, at, size, tracks);
      var videoAt = packet.VideoAt;
      var videoLeft = packet.VideoSize;
      var audioAt = (long[])packet.AudioAt.Clone();
      var audioLeft = (uint[])packet.AudioSize.Clone();

      for (var frame = 0; frame < packet.FrameCount; ++frame) {
        if (!packet.AudioOnly) {
          // A file cut short ends with the last whole frame before the cut.
          if (videoAt > data.Length - 4)
            yield break;
          var frameHeader = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(int)videoAt..]);
          var frameSize = (frameHeader & 0x1FFFF) * 4 + 4;
          // A frame that overruns its packet's video abandons the rest of the packet, and the walk
          // goes on with the next one, which is how FFmpeg reads it.
          if (frameSize + 4 > videoLeft)
            break;
          if (videoAt + 4 + frameSize > data.Length)
            yield break;

          pts += frameHeader >> 17;
          if (only is null or 0) {
            var picture = data.Slice((int)videoAt + 4, (int)frameSize).ToArray();
            SwapWords(picture);
            yield return new(0, picture, PresentationTimestamp: pts, IsKeyFrame: (picture[0] & 0x80) == 0);
          }

          videoAt += frameSize + 4;
          videoLeft -= frameSize + 4;
        }

        for (var t = 0; t < tracks.Length; ++t) {
          var length = frame + 1 < packet.FrameCount ? Math.Min(packet.AudioSlice[t], audioLeft[t]) : audioLeft[t];
          if (length == 0)
            continue;
          if (audioAt[t] + length > data.Length)
            yield break;

          var duration = _SampleCount(tracks[t], length);
          long? timestamp = duration == null ? null : samples[t];
          if (only == null || only == t + 1)
            yield return new(t + 1, data.Slice((int)audioAt[t], (int)length), timestamp, timestamp, duration, IsKeyFrame: true);
          samples[t] += duration ?? 0;
          audioAt[t] += length;
          audioLeft[t] -= length;
        }
      }

      at += size;
      size = packet.NextSize;
    }
  }

  /// <summary>Samples per channel in an audio slice, for the two codecs whose framing the container knows.</summary>
  /// <remarks>An Xbox ADPCM block is 36 bytes a channel and decodes to 64 samples, as FFmpeg counts them.</remarks>
  private static long? _SampleCount(_Track track, uint bytes) => track.Compression switch {
    WaveAdpcmXbox => bytes / (AdpcmBlockAlign * track.Channels) * 64,
    WavePcm when track.BitsPerSample >= 8 => bytes / (track.Channels * (track.BitsPerSample / 8)),
    _ => null,
  };
}
