using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Pmp;

/// <summary>Version-one PlayStation Portable PMP movie container.</summary>
[FormatMimeType("video/x-pmp")]
public sealed class PmpContainer : IVideoContainerReader<PmpContainer> {

  private const int _HEADER = 56;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly long[] _offsets;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _audioScale;

  private PmpContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    if (data.Length < _HEADER)
      throw new InvalidDataException("Truncated PMP header.");
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("PMP requires pmpm version 1.");

    var count = _Word(data.Span, 12);
    if (count > (uint)((data.Length - _HEADER) / 4))
      throw new InvalidDataException("Truncated PMP frame index.");
    var width = _Positive(data.Span, 16);
    var height = _Positive(data.Span, 20);
    var scale = _Positive(data.Span, 24);
    var rate = _Positive(data.Span, 28);
    var audioCount = _Word(data.Span, 36);
    if (audioCount > ushort.MaxValue)
      throw new InvalidDataException("PMP audio stream count exceeds 65535.");
    this._audioScale = audioCount == 0 ? 0 : _Positive(data.Span, 44);
    var sampleRate = audioCount == 0 ? 0 : _Positive(data.Span, 48);
    var stereo = _Word(data.Span, 52);
    if (audioCount != 0 && stereo > 1)
      throw new InvalidDataException("PMP audio stereo flag must be zero or one.");

    this._streams = new MediaStreamInfo[1 + (int)audioCount];
    this._streams[0] = new() {
      Index = 0, Kind = MediaStreamKind.Video,
      Codec = _VideoTag(_Word(data.Span, 8)),
      Width = width, Height = height, TimeBase = new(scale, rate),
      FrameRate = new(rate, scale), DeclaredFrameCount = count,
      ContainerPrivateData = data.Slice(32, 24),
    };
    for (var i = 1; i < this._streams.Length; ++i)
      this._streams[i] = new() {
        Index = i, Kind = MediaStreamKind.Audio, Codec = _AudioTag(_Word(data.Span, 32)),
        SampleRate = sampleRate, Channels = (int)stereo + 1, TimeBase = new(1, sampleRate),
      };

    this._offsets = new long[(int)count + 1];
    this._offsets[0] = _HEADER + 4L * count;
    for (var i = 0; i < (int)count; ++i)
      this._offsets[i + 1] = this._offsets[i] + (_Word(data.Span, _HEADER + 4 * i) >> 1);
  }

  public static string PrimaryExtension => ".pmp";
  public static string[] FileExtensions => [".pmp"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..4].SequenceEqual("pmpm"u8) && _Word(header, 4) == 1;

  public static PmpContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static PmpContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(PmpContainer container) => container._streams;

  public static VideoMetadata Metadata(PmpContainer container) => new() {
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(PmpContainer container) {
    long audioTimestamp = 0;
    for (var i = 0; i < container._offsets.Length - 1; ++i) {
      var group = container._Group(i);
      yield return container._VideoPacket(i, group);
      var at = 9 + 4 * (1 + group.Span[0] * (container._streams.Length - 1));
      at += (int)_Word(group.Span, 9);
      var lengthAt = 13;
      for (var stream = 1; stream < container._streams.Length; ++stream)
        for (var frame = 0; frame < group.Span[0]; ++frame) {
          var length = (int)_Word(group.Span, lengthAt);
          var timestamp = audioTimestamp + (long)frame * container._audioScale;
          yield return new(stream, group.Slice(at, length), timestamp, timestamp, container._audioScale, true);
          lengthAt += 4;
          at += length;
        }
      audioTimestamp += (long)group.Span[0] * container._audioScale;
    }
  }

  /// <summary>Read a video access unit directly via its index entry, without walking earlier groups.</summary>
  public static CodedPacket ReadVideoFrame(PmpContainer container, int frameIndex)
    => container._VideoPacket(frameIndex, container._Group(frameIndex));

  private CodedPacket _VideoPacket(int index, ReadOnlyMemory<byte> group) {
    var headerLength = 13 + 4 * group.Span[0] * (this._streams.Length - 1);
    return new(0, group.Slice(headerLength, (int)_Word(group.Span, 9)), index, index, 1,
      (_Word(this._data.Span, _HEADER + 4 * index) & 1) != 0,
      ContainerPrivateData: group.Slice(0, 9));
  }

  private ReadOnlyMemory<byte> _Group(int index) {
    if (index < 0 || index >= this._offsets.Length - 1)
      throw new ArgumentOutOfRangeException(nameof(index));
    var start = this._offsets[index];
    var end = this._offsets[index + 1];
    if (end > this._data.Length || end - start < 13)
      throw new InvalidDataException($"Truncated or invalid PMP group {index}.");
    var group = this._data.Slice((int)start, (int)(end - start));
    var sizes = 1 + group.Span[0] * (this._streams.Length - 1);
    var headerLength = 9 + 4 * sizes;
    if (headerLength > group.Length)
      throw new InvalidDataException($"Truncated PMP packet lengths in group {index}.");
    long total = headerLength;
    for (var i = 0; i < sizes; ++i)
      total += _Word(group.Span, 9 + 4 * i);
    if (total != group.Length)
      throw new InvalidDataException($"PMP packet lengths do not match index for group {index}.");
    return group;
  }

  internal static CodecTag _VideoTag(uint value) => value switch {
    0 => CodecTag.FromCharacters("mp4v"),
    1 => CodecTag.FromCharacters("H264"),
    _ => throw new NotSupportedException($"Unknown PMP video codec {value}."),
  };

  internal static CodecTag _AudioTag(uint value) => value switch {
    0 => CodecTag.FromCharacters(".mp3"),
    1 => CodecTag.FromCharacters("mp4a"),
    _ => throw new NotSupportedException($"Unknown PMP audio codec {value}."),
  };

  internal static uint _Word(ReadOnlySpan<byte> bytes, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

  private static int _Positive(ReadOnlySpan<byte> bytes, int offset) {
    var value = _Word(bytes, offset);
    if (value is 0 or > int.MaxValue)
      throw new InvalidDataException($"Invalid PMP header field at {offset}.");
    return (int)value;
  }
}
