using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Tmv;

namespace FileFormat.CreatureShockAvs;

/// <summary>Reads the native Creature Shock AVS container, independently of the picture decoder.</summary>
/// <remarks>Adapted from FFmpeg libavformat/avs.c (Aurelien Jacobs, LGPL-2.1-or-later).
/// The documented VOC type 1/2 sound blocks are read as unsigned mono PCM with independent sample timestamps.</remarks>
[FormatMimeType("video/x-creature-shock-avs")]
public sealed class CreatureShockAvsContainer : IVideoContainerReader<CreatureShockAvsContainer> {
  private readonly byte[] _data;
  private readonly MediaStreamInfo _video;

  private CreatureShockAvsContainer(byte[] data) {
    if (data.Length < 16 || MatchesSignature(data) != true)
      throw new InvalidDataException("Invalid Creature Shock AVS header.");
    this._data = data;
    var fps = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
    if (fps == 0)
      throw new InvalidDataException("Creature Shock AVS frame rate must be positive.");
    this._video = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CreatureShockAvsVideoDecoder.Tag, CodecId = "avs",
      Width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)),
      BitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)),
      FrameRate = new(fps, 1), TimeBase = new(1, fps),
      DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)),
    };
    CreatureShockAvsVideoDecoder.ValidateGeometry(this._video);
    if (this._video.BitsPerPixel != 8)
      throw new NotSupportedException("Creature Shock AVS container requires eight-bit colour.");
  }

  public static string PrimaryExtension => ".avs";
  public static string[] FileExtensions => [".avs"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) =>
    header.Length >= 4 && header[..4].SequenceEqual(new byte[] { 0x77, 0x57, 0x10, 0 });

  public static CreatureShockAvsContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static CreatureShockAvsContainer FromBytes(byte[] data) => new(data);
  public static CreatureShockAvsContainer FromFile(FileInfo file) => new(File.ReadAllBytes(file.FullName));

  public static IReadOnlyList<MediaStreamInfo> Streams(CreatureShockAvsContainer container) {
    var audio = new VocSound();
    foreach (var block in container._Blocks()) {
      if (block.Span[1] != 2)
        continue;
      foreach (var _ in audio.Feed(block[4..])) { }
      if (audio.SampleRate != 0)
        return [container._video, new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
          TimeBase = new(1, audio.SampleRate), SampleRate = audio.SampleRate,
          Channels = 1, BitsPerSample = 8, CodecPrivateData = TmvContainer.WaveFormat(audio.SampleRate, 1),
        }];
    }
    audio.Finish();
    return [container._video];
  }

  public static IEnumerable<CodedPacket> ReadPackets(CreatureShockAvsContainer container) {
    var pending = new List<ReadOnlyMemory<byte>>();
    var audio = new VocSound();
    long frame = 0;
    var fullPalette = false;
    var paletteBytes = 0;
    foreach (var block in container._Blocks()) {
      switch (block.Span[1]) {
        case 3:
          if (block.Length is < 8 or > 776 || paletteBytes > ushort.MaxValue - block.Length)
            throw new InvalidDataException("Invalid or excessive pending AVS palette data.");
          paletteBytes += block.Length;
          pending.Add(block);
          if (block.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(block.Span[4..]) == 0
              && BinaryPrimitives.ReadUInt16LittleEndian(block.Span[6..]) == 256)
            fullPalette = true;
          break;
        case 1:
          var key = block.Span[0] == 0 && fullPalette;
          ReadOnlyMemory<byte> packet = block;
          if (pending.Count != 0) {
            var length = block.Length;
            foreach (var palette in pending)
              length = checked(length + palette.Length);
            var bytes = new byte[length];
            var offset = 0;
            foreach (var palette in pending) {
              palette.Span.CopyTo(bytes.AsSpan(offset));
              offset += palette.Length;
            }
            block.Span.CopyTo(bytes.AsSpan(offset));
            packet = bytes;
            pending.Clear();
            paletteBytes = 0;
          }
          yield return new(0, packet, frame, frame, 1, key);
          ++frame;
          fullPalette = false;
          break;
        case 2:
          foreach (var audioPacket in audio.Feed(block[4..]))
            yield return audioPacket;
          break;
        case 4:
          // Game-specific commands do not affect decoded pictures or sound.
          break;
        default:
          throw new NotSupportedException($"Unknown Creature Shock AVS block type {block.Span[1]}.");
      }
    }
    audio.Finish();
  }

  // VOC blocks are a continuous byte stream even where AVS splits them around video frames.
  private sealed class VocSound {
    private readonly byte[] _header = new byte[6];
    private int _headerLength;
    private int _remaining;
    private bool _ended;
    private long _position;

    public int SampleRate { get; private set; }

    public IEnumerable<CodedPacket> Feed(ReadOnlyMemory<byte> data) {
      var cursor = 0;
      while (cursor < data.Length) {
        if (this._ended) {
          if (data.Span[cursor++] != 0)
            throw new InvalidDataException("AVS VOC data follows its end marker.");
          continue;
        }

        if (this._remaining != 0) {
          var count = Math.Min(this._remaining, data.Length - cursor);
          yield return new(1, data.Slice(cursor, count), this._position, this._position, count, true);
          cursor += count;
          this._remaining -= count;
          this._position += count;
          continue;
        }

        if (this._headerLength == 0) {
          var type = data.Span[cursor++];
          if (type == 0) {
            this._ended = true;
            continue;
          }
          if (type is not (1 or 2))
            throw new NotSupportedException($"Creature Shock AVS VOC block type {type} is not supported.");
          this._header[0] = type;
          this._headerLength = 1;
        }

        var headerSize = this._header[0] == 1 ? 6 : 4;
        var needed = Math.Min(headerSize - this._headerLength, data.Length - cursor);
        data.Span.Slice(cursor, needed).CopyTo(this._header.AsSpan(this._headerLength));
        this._headerLength += needed;
        cursor += needed;
        if (this._headerLength != headerSize)
          continue;

        var length = this._header[1] | this._header[2] << 8 | this._header[3] << 16;
        if (this._header[0] == 1) {
          if (length < 2)
            throw new InvalidDataException("AVS VOC sound length excludes its required format bytes.");
          if (this._header[5] != 0)
            throw new NotSupportedException($"Creature Shock AVS VOC packing {this._header[5]} is not unsigned 8-bit PCM.");
          var rate = 1000000 / (256 - this._header[4]);
          if (this.SampleRate != 0 && this.SampleRate != rate)
            throw new NotSupportedException("Creature Shock AVS VOC sample rate changes mid-stream.");
          this.SampleRate = rate;
          length -= 2;
        } else if (this.SampleRate == 0 || length == 0)
          throw new InvalidDataException("AVS VOC continuation lacks a sound format or a positive length.");

        this._remaining = length;
        this._headerLength = 0;
      }
    }

    public void Finish() {
      if (this._remaining != 0 || this._headerLength != 0)
        throw new InvalidDataException("Truncated AVS VOC sound block.");
    }
  }

  private IEnumerable<ReadOnlyMemory<byte>> _Blocks() {
    var offset = 16;
    while (offset < this._data.Length) {
      if (this._data.Length - offset < 2)
        throw new InvalidDataException("Truncated AVS frame marker.");
      if (BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(offset)) == 0)
        yield break;
      if (this._data.Length - offset < 4)
        throw new InvalidDataException("Truncated AVS frame header.");
      var length = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(offset + 2));
      if (length < 4 || length > this._data.Length - offset)
        throw new InvalidDataException("Invalid or truncated AVS frame length.");
      var end = offset + length;
      offset += 4;
      while (offset < end) {
        if (end - offset < 4)
          throw new InvalidDataException("Truncated AVS block header.");
        var size = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(offset + 2));
        if (size < 4 || size > end - offset)
          throw new InvalidDataException("Invalid AVS block length.");
        yield return this._data.AsMemory(offset, size);
        offset += size;
      }
    }
  }
}
