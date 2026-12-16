using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.GngAni;

/// <summary>Indexed sprite sets from Guts'n'Garters ANI animation files.</summary>
[FormatMimeType("video/x-gng-ani")]
public sealed class GngAniContainer : IVideoContainerReader<GngAniContainer> {

  private const int _FRAME_HEADER_SIZE = 518;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("GGAn");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int[][] _frames;

  private GngAniContainer(ReadOnlyMemory<byte> data, int[][] frames) {
    this._data = data;
    this._frames = frames;
  }

  public static string PrimaryExtension => ".ani";
  public static string[] FileExtensions => [".ani"];

  // Neither flavour has a file magic. The set marker is not a file signature.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static GngAniContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static GngAniContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static GngAniContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(GngAniContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var result = new MediaStreamInfo[container._frames.Length];
    for (var i = 0; i < result.Length; ++i)
      result[i] = new() {
        Index = i,
        Kind = MediaStreamKind.Video,
        Codec = _CODEC,
        CodecId = "gg-ani",
        BitsPerPixel = 8,
        DeclaredFrameCount = container._frames[i].Length - 1,
      };

    return result;
  }

  public static VideoMetadata Metadata(GngAniContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = new MediaStreamMetadata[container._frames.Length];
    for (var i = 0; i < streams.Length; ++i)
      streams[i] = new(i, MediaStreamKind.Video, _CODEC);

    return new() { Streams = streams };
  }

  public static IEnumerable<CodedPacket> ReadPackets(GngAniContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container._frames.Length; ++i)
      foreach (var packet in ReadPackets(container, i))
        yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(GngAniContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)streamIndex >= (uint)container._frames.Length)
      yield break;

    for (var i = 0; i < container._frames[streamIndex].Length - 1; ++i)
      yield return ReadPacket(container, streamIndex, i);
  }

  /// <summary>Reads one sprite directly using the set and frame offset tables.</summary>
  public static CodedPacket ReadPacket(GngAniContainer container, int streamIndex, int frameIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)streamIndex >= (uint)container._frames.Length)
      throw new ArgumentOutOfRangeException(nameof(streamIndex));

    var offsets = container._frames[streamIndex];
    if ((uint)frameIndex >= (uint)(offsets.Length - 1))
      throw new ArgumentOutOfRangeException(nameof(frameIndex));

    var data = container._data.Slice(offsets[frameIndex], offsets[frameIndex + 1] - offsets[frameIndex]);
    if (data.Length <= _FRAME_HEADER_SIZE || BinaryPrimitives.ReadUInt16LittleEndian(data.Span[516..]) != 0x00FE)
      throw new InvalidDataException("GnG ANI frame header is truncated or its marker is invalid.");

    for (var at = _FRAME_HEADER_SIZE; at < data.Length; ++at) {
      switch (data.Span[at]) {
        case 0xFF:
          return new(streamIndex, data, IsKeyFrame: true);
        case 0xFE:
          ++at;
          break;
      }
    }

    throw new InvalidDataException("GnG ANI frame has no complete opcode terminator.");
  }

  private static GngAniContainer _Open(ReadOnlyMemory<byte> data) {
    var bytes = data.Span;
    if (bytes.Length < 4)
      throw new InvalidDataException("GnG ANI set count is truncated.");

    var sets = _ReadOffsets(bytes, 4, 4, _ReadUInt32(bytes, 0), bytes.Length);
    var frames = new int[sets.Length - 1][];
    for (var i = 0; i < frames.Length; ++i) {
      var start = sets[i];
      var end = sets[i + 1];
      if (end - start < 8 || _ReadUInt32(bytes, start) != 1)
        throw new InvalidDataException("GnG ANI sprite set header is truncated or its marker is invalid.");

      frames[i] = _ReadOffsets(bytes, start + 8, start, _ReadUInt32(bytes, start + 4), end);
    }

    return new(data, frames);
  }

  private static int[] _ReadOffsets(ReadOnlySpan<byte> data, int table, int origin, uint count, int end) {
    if (table > end || count > (uint)((end - table) / 4))
      throw new InvalidDataException("GnG ANI offset table exceeds its enclosing range.");

    var minimum = table + (int)count * 4;
    var result = new int[(int)count + 1];
    for (var i = 0; i < (int)count; ++i) {
      var offset = origin + 4L * _ReadUInt32(data, table + i * 4);
      if (offset < minimum || offset >= end || (i != 0 && offset <= result[i - 1]))
        throw new InvalidDataException("GnG ANI offset is outside its enclosing range or not increasing.");

      result[i] = (int)offset;
    }

    result[^1] = end;
    return result;
  }

  private static uint _ReadUInt32(ReadOnlySpan<byte> data, int at)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
