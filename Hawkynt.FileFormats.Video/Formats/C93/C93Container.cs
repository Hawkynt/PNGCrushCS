using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.C93;

/// <summary>Sector-indexed Cyberia video with frame-local palettes and Creative VOC chunks.</summary>
[FormatMimeType("video/x-c93")]
[FormatDetectionPriority(999)]
public sealed class C93Container : IVideoContainerReader<C93Container> {

  internal const int SectorSize = 2048;
  internal const int OffsetTableSize = 128;
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("C93 ");
  internal static readonly CodecTag AudioTag = CodecTag.FromCharacters("VOC ");
  internal static readonly Rational FrameTime = new(2, 25);
  private readonly ReadOnlyMemory<byte> _data;
  private readonly Block[] _blocks;
  private readonly int _frameCount;
  private readonly Lazy<AudioLayout> _audio;

  private sealed record AudioLayout(bool Present, C93Pcm? Pcm, long[] SampleOffsets);

  private readonly record struct Block(int Start, int Length, int Frames);
  private readonly record struct Frame(ReadOnlyMemory<byte> Video, ReadOnlyMemory<byte> Palette, ReadOnlyMemory<byte> Sound);

  private C93Container(ReadOnlyMemory<byte> data, Block[] blocks, int frameCount) {
    this._data = data;
    this._blocks = blocks;
    this._frameCount = frameCount;
    this._audio = new(this._InspectAudio);
  }

  public static string PrimaryExtension => ".c93";
  public static string[] FileExtensions => [".c93"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < SectorSize)
      return null;
    try {
      var blocks = _Index(header, out _);
      if (header.Length >= SectorSize + OffsetTableSize) {
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[SectorSize..]);
        if (offset < OffsetTableSize || offset > blocks[0].Length - 6)
          return null;
      }

      return true;
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static C93Container FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static C93Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var blocks = _Index(data, out var count);
    return new(data, blocks, count);
  }

  public static C93Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static Block[] _Index(ReadOnlySpan<byte> data, out int count) {
    if (data.Length < SectorSize)
      throw new InvalidDataException("C93 sector index is truncated.");

    var blocks = new List<Block>();
    var sector = 1;
    count = 0;
    for (var i = 0; i < SectorSize; i += 4) {
      var record = data.Slice(i, 4);
      var length = record[2];
      if (length == 0)
        break;
      var frames = record[3];
      if (BinaryPrimitives.ReadUInt16LittleEndian(record) != sector || frames is 0 or > 32)
        throw new InvalidDataException("C93 sector index is not contiguous or has an invalid frame count.");

      blocks.Add(new(sector * SectorSize, length * SectorSize, frames));
      sector += length;
      count += frames;
    }

    if (count == 0)
      throw new InvalidDataException("C93 sector index is empty.");
    return blocks.ToArray();
  }

  private Frame _Read(Block block, int frame) {
    if (block.Start > this._data.Length - OffsetTableSize)
      throw new InvalidDataException("C93 frame offset table is truncated.");
    var offsets = this._data.Span.Slice(block.Start, OffsetTableSize);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(offsets[(frame * 4)..]);
    var end = frame + 1 == block.Frames ? (uint)block.Length
      : BinaryPrimitives.ReadUInt32LittleEndian(offsets[((frame + 1) * 4)..]);
    if (offset < OffsetTableSize || end > block.Length || offset >= end
        || (frame > 0 && offset <= BinaryPrimitives.ReadUInt32LittleEndian(offsets[((frame - 1) * 4)..])))
      throw new InvalidDataException("C93 frame offsets are invalid.");

    var at = block.Start + (int)offset;
    var limit = Math.Min(block.Start + (int)end, this._data.Length);
    var video = this._Field(ref at, limit);
    var palette = this._Field(ref at, limit);
    if (palette.Length is not (0 or 768))
      throw new InvalidDataException("C93 palette must contain 768 bytes.");
    var sound = this._Field(ref at, limit);
    return new(video, palette, sound);
  }

  private ReadOnlyMemory<byte> _Field(ref int at, int limit) {
    if (at > limit - 2)
      throw new InvalidDataException("C93 frame field length is truncated.");
    var length = BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[at..]);
    at += 2;
    if (length > limit - at)
      throw new InvalidDataException("C93 frame field is truncated.");
    var result = this._data.Slice(at, length);
    at += length;
    return result;
  }

  private AudioLayout _InspectAudio() {
    var present = false;
    var native = true;
    C93Pcm? pcm = null;
    var offsets = new long[this._frameCount];
    var number = 0;
    long samples = 0;
    try {
      foreach (var block in this._blocks)
        for (var i = 0; i < block.Frames; ++i) {
          var sound = this._Read(block, i).Sound;
          offsets[number++] = samples;
          if (sound.IsEmpty)
            continue;
          present = true;
          if (!C93Voc.TryPcm(sound.Span, out var format, out _, out var length) || (pcm.HasValue && pcm.Value != format)) {
            native = false;
            continue;
          }

          pcm = format;
          samples += length / format.Alignment;
        }
    } catch (InvalidDataException) {
      // The packet walk reports damage at the affected frame.
    }

    return new(present, native ? pcm : null, offsets);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(C93Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag, CodecId = "c93",
      Width = 320, Height = 192, BitsPerPixel = 8, TimeBase = FrameTime,
      FrameRate = new(25, 2), DeclaredFrameCount = container._frameCount,
    };
    var audio = container._audio.Value;
    if (!audio.Present)
      return [video];
    return [video, audio.Pcm is { } pcm ? pcm.Describe() : new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "voc", TimeBase = FrameTime,
    }];
  }

  private IEnumerable<CodedPacket> _Packets(Frame frame, int number) {
    var payload = new byte[1 + frame.Video.Length + frame.Palette.Length];
    payload[0] = (byte)((number == 0 ? 2 : 0) | (frame.Palette.IsEmpty ? 0 : 1));
    frame.Video.Span.CopyTo(payload.AsSpan(1));
    frame.Palette.Span.CopyTo(payload.AsSpan(1 + frame.Video.Length));
    yield return new(0, payload, number, number, 1, number == 0);
    if (frame.Sound.IsEmpty)
      yield break;
    var audio = this._audio.Value;
    if (audio.Pcm is { } pcm && C93Voc.TryPcm(frame.Sound.Span, out _, out var offset, out var length)) {
      var sample = audio.SampleOffsets[number];
      yield return new(1, frame.Sound.Slice(offset, length), sample, sample, length / pcm.Alignment, true,
        ContainerPrivateData: frame.Sound);
    } else
      yield return new(1, frame.Sound, number, number, IsKeyFrame: true);
  }

  public static IEnumerable<CodedPacket> ReadPackets(C93Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var number = 0;
    foreach (var block in container._blocks)
      for (var i = 0; i < block.Frames; ++i)
        foreach (var packet in container._Packets(container._Read(block, i), number++))
          yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadFrame(C93Container container, int frameNumber) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)frameNumber >= (uint)container._frameCount)
      throw new ArgumentOutOfRangeException(nameof(frameNumber));
    var local = frameNumber;
    foreach (var block in container._blocks) {
      if (local < block.Frames)
        return container._Packets(container._Read(block, local), frameNumber);
      local -= block.Frames;
    }

    throw new InvalidDataException("C93 frame index is inconsistent.");
  }

  public static VideoMetadata Metadata(C93Container container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }
}
