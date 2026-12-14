using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.CreatureShockAvs;

/// <summary>Reads the native Creature Shock AVS container, independently of the picture decoder.</summary>
/// <remarks>Adapted from FFmpeg libavformat/avs.c (Aurelien Jacobs, LGPL-2.1-or-later).
/// VOC audio blocks are exposed verbatim, not interpreted as complete VOC files.</remarks>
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
    foreach (var block in container._Blocks())
      if (block.Span[1] == 2)
        return [container._video, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("VOC "), CodecId = "voc" }];
    return [container._video];
  }

  public static IEnumerable<CodedPacket> ReadPackets(CreatureShockAvsContainer container) {
    var pending = new List<ReadOnlyMemory<byte>>();
    long frame = 0;
    var fullPalette = false;
    foreach (var block in container._Blocks()) {
      switch (block.Span[1]) {
        case 3:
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
          }
          yield return new(0, packet, frame, frame, 1, key);
          ++frame;
          fullPalette = false;
          break;
        case 2:
          yield return new(1, block[4..]);
          break;
        case 4:
          // Game-specific commands do not affect decoded pictures or sound.
          break;
        default:
          throw new NotSupportedException($"Unknown Creature Shock AVS block type {block.Span[1]}.");
      }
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
