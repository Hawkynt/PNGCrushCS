using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Jv;

/// <summary>Indexed Bitmap Brothers JV video and unsigned mono PCM audio.</summary>
[FormatMimeType("video/x-jv")]
public sealed class JvContainer : IVideoContainerReader<JvContainer> {

  internal const int HeaderSize = 104;
  internal const int EntrySize = 16;
  internal const int PaletteSize = 768;
  internal static ReadOnlySpan<byte> Copyright => " Compression by John M Phillips Copyright (C) 1995 The Bitmap Brothers Ltd."u8;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("JV  ");
  internal static readonly CodecTag AudioCodec = new(1); // WAVE_FORMAT_PCM, unsigned at 8 bits.

  private readonly record struct _Slot(long Offset, int Size, int AudioSize, int VideoSize, int PaletteBytes, byte Type, long AudioTimestamp);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly _Slot[] _slots;
  private readonly int _width, _height, _delay, _sampleRate;

  private JvContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Invalid or truncated JV header.");

    var header = data.Span;
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(header[80..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(header[82..]);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[84..]);
    this._delay = BinaryPrimitives.ReadUInt16LittleEndian(header[86..]);
    this._sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(header[92..]);
    if (this._width == 0 || this._height == 0 || this._delay == 0 || this._sampleRate == 0)
      throw new InvalidDataException("JV has invalid geometry or timing.");

    long offset = HeaderSize + count * EntrySize;
    if (offset > data.Length)
      throw new InvalidDataException("Truncated JV frame index.");

    this._slots = new _Slot[count];
    long audioTimestamp = 0;
    for (var i = 0; i < count; ++i) {
      var entry = header.Slice(HeaderSize + i * EntrySize, EntrySize);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(entry);
      var audio = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
      var video = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
      var palette = entry[12] != 0 ? PaletteSize : 0;
      if (size > int.MaxValue || audio > 0xFFFFFF || video > 0xFFFFFF || (long)audio + video + palette > size)
        throw new InvalidDataException($"Invalid JV chunk sizes in slot {i}.");
      if (entry[13] != 0)
        throw new NotSupportedException($"JV audio type {entry[13]} in slot {i} is not PCM8.");

      this._slots[i] = new(offset, (int)size, (int)audio, (int)video, palette, entry[14], audioTimestamp);
      offset += size;
      audioTimestamp += audio;
    }
  }

  public static string PrimaryExtension => ".jv";
  public static string[] FileExtensions => [".jv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 + Copyright.Length && header[..2].SequenceEqual("JV"u8)
      && header.Slice(4, Copyright.Length).SequenceEqual(Copyright) ? true : null;

  public static JvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static JvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static JvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(JvContainer container) => [
    new() {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
      SampleRate = container._sampleRate, Channels = 1, BitsPerSample = 8,
      TimeBase = new(1, container._sampleRate),
    },
    new() {
      Index = 1, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "jv",
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      TimeBase = new(container._delay, 1000), FrameRate = new(1000, container._delay),
      DeclaredFrameCount = container._slots.Length, ContainerPrivateData = container._data[..HeaderSize],
    },
  ];

  public static VideoMetadata Metadata(JvContainer container) => new() {
    Streams = [new(0, MediaStreamKind.Audio, AudioCodec), new(1, MediaStreamKind.Video, VideoCodec)],
  };

  public static IEnumerable<CodedPacket> ReadPackets(JvContainer container) {
    for (var i = 0; i < container._slots.Length; ++i)
      foreach (var packet in ReadSlot(container, i))
        yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(JvContainer container, int streamIndex) {
    if (streamIndex is not (0 or 1))
      yield break;
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  /// <summary>Reads one indexed chunk without walking the preceding chunks.</summary>
  public static IEnumerable<CodedPacket> ReadSlot(JvContainer container, int slotIndex) {
    if ((uint)slotIndex >= (uint)container._slots.Length)
      throw new ArgumentOutOfRangeException(nameof(slotIndex));

    var slot = container._slots[slotIndex];
    if (slot.Offset + slot.Size > container._data.Length)
      throw new InvalidDataException($"Truncated JV chunk in slot {slotIndex}.");

    var at = (int)slot.Offset;
    if (slot.AudioSize != 0) {
      var privateData = new byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(privateData, slotIndex);
      yield return new(0, container._data.Slice(at, slot.AudioSize), slot.AudioTimestamp,
        slot.AudioTimestamp, slot.AudioSize, true, ContainerPrivateData: privateData);
    }

    var videoBytes = slot.VideoSize + slot.PaletteBytes;
    if (videoBytes == 0)
      yield break;

    // FFmpeg-compatible codec packet: video length, coding type, video bytes, optional RGB palette.
    var payload = new byte[5 + videoBytes];
    BinaryPrimitives.WriteInt32LittleEndian(payload, slot.VideoSize);
    payload[4] = slot.Type;
    container._data.Span.Slice(at + slot.AudioSize, videoBytes).CopyTo(payload.AsSpan(5));
    yield return new(1, payload, slotIndex, slotIndex, 1, slot.Type != 1);
  }
}
