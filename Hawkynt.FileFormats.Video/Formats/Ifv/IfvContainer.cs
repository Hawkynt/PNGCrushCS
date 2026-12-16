using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Ifv;

/// <summary>Indexed IFV CCTV DVR recordings, carrying H.264 and optional mono PCM.</summary>
/// <remarks>
/// Layout derived from FFmpeg libavformat/ifv.c, copyright 2019 Swaraj Hota,
/// LGPL-2.1-or-later. See SPEC.md. No recorder-compatible writer is documented.
/// </remarks>
[FormatMimeType("video/x-ifv")]
public sealed class IfvContainer : IVideoContainerReader<IfvContainer> {

  private const int _VIDEO_INDEX = 0xf8;
  private const int _AUDIO_INDEX = 0x14918;
  private const int _VIDEO_ENTRY = 28;
  private const int _AUDIO_ENTRY = 24;
  private const int _GROUP_HEADER = 48;
  private static ReadOnlySpan<byte> _Signature => [0x11, 0xd2, 0xd3, 0xab, 0xba, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0, 0xc0, 0x0c, 0x20, 0x53, 0x65, 0x44];
  private static readonly CodecTag _H264 = CodecTag.FromCharacters("H264");
  private static readonly CodecTag _GRAW = CodecTag.FromCharacters("GRAW");
  private static readonly CodecTag _PCMU = CodecTag.FromCharacters("PCMU");

  private readonly MediaStreamInfo[] _streams;
  private readonly uint _videoCount;
  private readonly uint _audioCount;

  private IfvContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    if (data.Length < _VIDEO_INDEX || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Invalid or truncated IFV recording header.");

    var video = new CodecTag(_U32(data, 0x68));
    var audio = new CodecTag(_U32(data, 0x9c));
    this._videoCount = _U32(data, 0xe4);
    var audioCount = _U32(data, 0xe8);
    var hasAudio = audio == _GRAW || (audio != _PCMU && audioCount != 0);
    this._audioCount = hasAudio ? audioCount : 0;
    var sampleRate = _U32(data, 0x98);
    if (hasAudio && sampleRate > int.MaxValue)
      throw new InvalidDataException("IFV audio sample rate exceeds the supported range.");

    var videoStream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video,
      Codec = video == _H264 ? CodecTag.FromCharacters("avc1") : video,
      Handler = video,
      CodecId = video == _H264 ? "h264" : video.ToString(),
      Width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[0x5c..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[0x5e..]),
      TimeBase = new Rational(1, 1000),
    };
    this._streams = hasAudio
      ? [videoStream, new() {
        Index = 1, Kind = MediaStreamKind.Audio,
        Codec = audio == _GRAW ? CodecTag.FromCharacters("sowt") : audio,
        Handler = audio,
        CodecId = audio == _GRAW ? "pcm_s16le" : audio.ToString(),
        SampleRate = (int)sampleRate,
        Channels = audio == _GRAW ? 1 : 0,
        BitsPerSample = audio == _GRAW ? 16 : 0,
        TimeBase = new Rational(1, 1000),
      }]
      : [videoStream];
  }

  /// <summary>The recording bytes, retained for zero-copy packet access.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".ifv";
  public static string[] FileExtensions => [".ifv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith(_Signature) ? true : null;

  public static IfvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static IfvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IfvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(IfvContainer container)
    => container._streams;

  public static VideoMetadata Metadata(IfvContainer container) => new() {
    CreationTime = DateTimeOffset.FromUnixTimeSeconds(_U32(container.Data, 0x34)),
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  private readonly record struct _Entry(int Offset, int Size, uint Pts, int Stream);

  private static int _TableEnd(int start, uint count, int stride, int limit) {
    var end = start + (long)count * stride;
    if (start > limit || end > limit)
      throw new InvalidDataException("IFV index table exceeds its recording bounds.");
    return (int)end;
  }

  private static IEnumerable<_Entry> _Entries(ReadOnlyMemory<byte> data, int start, uint count,
    int stride, int stream, int payloadStart) {
    for (var i = 0u; i < count; ++i, start += stride) {
      var offset = _U32(data, start);
      var size = _U32(data, start + 4);
      if (size == 0 || offset < (uint)payloadStart || (ulong)offset + size > (ulong)data.Length)
        continue;
      yield return new((int)offset, (int)size, _U32(data, start + 16), stream);
    }
  }

  private static IEnumerable<_Entry> _Index(IfvContainer container) {
    var data = container.Data;
    var videoAt = _VIDEO_INDEX;
    var audioAt = _AUDIO_INDEX;
    var videoCount = container._videoCount;
    var audioCount = container._audioCount;
    var hasAudio = container._streams.Length == 2;
    var initial = true;

    while (videoCount != 0 || audioCount != 0) {
      var videoEnd = _TableEnd(videoAt, videoCount, _VIDEO_ENTRY,
        initial && hasAudio ? Math.Min(data.Length, _AUDIO_INDEX) : data.Length);
      if (!initial)
        audioAt = videoEnd;
      var payloadStart = hasAudio
        ? _TableEnd(audioAt, audioCount, _AUDIO_ENTRY, data.Length)
        : videoEnd;

      using var video = _Entries(data, videoAt, videoCount, _VIDEO_ENTRY, 0, payloadStart).GetEnumerator();
      using var audio = _Entries(data, audioAt, audioCount, _AUDIO_ENTRY, 1, payloadStart).GetEnumerator();
      var v = video.MoveNext();
      var a = audio.MoveNext();
      var nextGroup = -1;
      while (v || a) {
        var takeVideo = v && (!a || video.Current.Pts <= audio.Current.Pts);
        var entry = takeVideo ? video.Current : audio.Current;
        nextGroup = entry.Offset + entry.Size;
        yield return entry;
        if (takeVideo)
          v = video.MoveNext();
        else
          a = audio.MoveNext();
      }

      if (nextGroup < 0 || nextGroup == data.Length)
        yield break;
      if (data.Length - nextGroup < _GROUP_HEADER)
        throw new InvalidDataException("Truncated IFV continuation index header.");

      videoCount = _U32(data, nextGroup + 28);
      audioCount = hasAudio ? _U32(data, nextGroup + 32) : 0;
      videoAt = nextGroup + _GROUP_HEADER;
      initial = false;
    }
  }

  private static CodedPacket _Packet(IfvContainer container, _Entry entry) {
    var payload = container.Data.Slice(entry.Offset, entry.Size);
    var key = entry.Stream == 1 && container._streams[1].Handler == _GRAW
      || entry.Stream == 0 && container._streams[0].Handler == _H264 && _IsIdr(payload.Span);
    return new(entry.Stream, payload, PresentationTimestamp: entry.Pts, IsKeyFrame: key);
  }

  private static bool _IsIdr(ReadOnlySpan<byte> payload) {
    for (var i = 0; i <= payload.Length - 4; ++i)
      if (payload[i] == 0 && payload[i + 1] == 0 && payload[i + 2] == 1 && (payload[i + 3] & 0x1f) == 5)
        return true;
    return false;
  }

  /// <summary>Walks indexed payloads in timestamp order, skipping invalid entries.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(IfvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var entry in _Index(container))
      yield return _Packet(container, entry);
  }

  public static IEnumerable<CodedPacket> ReadPackets(IfvContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  /// <summary>Starts the indexed packet walk at the last H.264 IDR at or before the timestamp.</summary>
  public static IEnumerable<CodedPacket> ReadFromKeyFrame(IfvContainer container, long timestamp) {
    _Entry? key = null;
    foreach (var entry in _Index(container))
      if (entry.Stream == 0 && entry.Pts <= timestamp && _Packet(container, entry).IsKeyFrame
          && (key == null || entry.Pts >= key.Value.Pts))
        key = entry;

    if (key == null)
      yield break;
    var started = false;
    foreach (var entry in _Index(container)) {
      started |= entry == key.Value;
      if (started)
        yield return _Packet(container, entry);
    }
  }

  private static uint _U32(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[offset..]);
}
