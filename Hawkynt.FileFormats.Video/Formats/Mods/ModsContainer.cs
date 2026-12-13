using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mods;

/// <summary>Nintendo DS MODSN2/MODSN3 packet container, including opaque inline audio.</summary>
[FormatMimeType("video/x-mods")]
public sealed class ModsContainer : IVideoContainerReader<ModsContainer> {

  internal const int HeaderSize = 48;
  internal const int FpsScale = 1 << 24;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("MOBI");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _indexAt;
  private readonly int _indexCount;
  private readonly int _packetEnd;
  private readonly int _firstOffset;
  private readonly uint _frameCount;
  private readonly uint _fps;
  private readonly int _width;
  private readonly int _height;

  private ModsContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid or truncated MODS N2/N3 header.");

    this._frameCount = Read32(span, 8);
    var width = Read32(span, 12);
    var height = Read32(span, 16);
    this._fps = Read32(span, 20);
    if (width > int.MaxValue || height > int.MaxValue || this._fps == 0)
      throw new InvalidDataException("Invalid MODS dimensions or frame rate.");
    this._width = (int)width;
    this._height = (int)height;

    var indexAt = Read32(span, 40);
    var count = Read32(span, 44);
    if (indexAt < HeaderSize || count == 0 || count > this._frameCount)
      throw new InvalidDataException("Invalid MODS keyframe table.");

    var audioAt = Read32(span, 36);
    if (audioAt != 0 && (audioAt < HeaderSize || audioAt >= indexAt))
      throw new InvalidDataException("Invalid MODS audio codebook offset.");

    if (indexAt > span.Length) {
      // Only the two observed canonical header layouts provide a first packet
      // offset without the index. Do not scan for a plausible descriptor.
      var first = span[5] == (byte)'2' ? HeaderSize
        : span.Length >= HeaderSize + 4 && span.Slice(HeaderSize, 4).SequenceEqual("HE\0\0"u8)
          ? HeaderSize + 4 : -1;
      if (first < 0 || first > span.Length - 4 || (audioAt != 0 && audioAt < first))
        throw new InvalidDataException("Missing MODS keyframe table and no canonical first record.");

      this._firstOffset = first;
      this._indexAt = span.Length;
      this._packetEnd = audioAt != 0 && audioAt < span.Length ? (int)audioAt : span.Length;
      this._indexCount = 0;
      return;
    }

    if (count * 8L > span.Length - (long)indexAt)
      throw new InvalidDataException("Truncated MODS keyframe table.");

    this._indexAt = (int)indexAt;
    this._indexCount = (int)count;
    this._packetEnd = audioAt == 0 ? this._indexAt : (int)audioAt;

    var previousFrame = 0u;
    var previousOffset = 0u;
    for (var i = 0; i < this._indexCount; ++i) {
      var (frame, offset) = this._Entry(i);
      if (frame >= this._frameCount || offset < HeaderSize || offset > this._packetEnd - 4
          || (i == 0 ? frame != 0 : frame <= previousFrame || offset <= previousOffset))
        throw new InvalidDataException("Invalid MODS keyframe index coordinates.");
      previousFrame = frame;
      previousOffset = offset;
    }

    this._firstOffset = (int)this._Entry(0).Offset;
  }

  /// <summary>Audio codec number as stored in the MODS header.</summary>
  public ushort AudioCodec => BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[24..]);
  /// <summary>Number of inline audio channels.</summary>
  public ushort AudioChannels => BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[26..]);
  /// <summary>Inline audio sampling rate.</summary>
  public uint AudioSampleRate => Read32(this._data.Span, 28);

  public static string PrimaryExtension => ".mods";
  public static string[] FileExtensions => [".mods"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 20 && (header[..8].SequenceEqual("MODSN3\x0A\0"u8) || header[..8].SequenceEqual("MODSN2\x0A\0"u8))
       && Read32(header, 8) != 0 && Read32(header, 12) != 0 && Read32(header, 16) != 0;

  public static ModsContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static ModsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static ModsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var prefixLength = container._firstOffset - HeaderSize;
    var suffixLength = container._indexAt - container._packetEnd;
    var privateData = new byte[checked(13 + prefixLength + suffixLength)];
    container._data.Span.Slice(24, 8).CopyTo(privateData);
    BinaryPrimitives.WriteUInt32LittleEndian(privateData.AsSpan(8), (uint)prefixLength);
    privateData[12] = container._data.Span[5];
    container._data.Span.Slice(HeaderSize, prefixLength).CopyTo(privateData.AsSpan(13));
    container._data.Span.Slice(container._packetEnd, suffixLength).CopyTo(privateData.AsSpan(13 + prefixLength));

    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Codec,
      CodecId = "mobiclip",
      Width = container._width, Height = container._height,
      FrameRate = new Rational(container._fps, FpsScale),
      TimeBase = new Rational(FpsScale, container._fps),
      DeclaredFrameCount = container._frameCount,
      ContainerPrivateData = privateData,
    }];
  }

  public static VideoMetadata Metadata(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(0);
  }

  public static IEnumerable<CodedPacket> ReadPackets(ModsContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Walks from the indexed keyframe at or before the requested frame.</summary>
  public IEnumerable<CodedPacket> ReadFromKeyFrame(uint frame) {
    if (this._indexCount == 0)
      throw new InvalidDataException("Cannot seek in MODS without its keyframe table.");
    if (frame >= this._frameCount)
      throw new ArgumentOutOfRangeException(nameof(frame));

    var low = 0;
    var high = this._indexCount - 1;
    while (low < high) {
      var mid = low + (high - low + 1) / 2;
      if (this._Entry(mid).Frame <= frame)
        low = mid;
      else
        high = mid - 1;
    }

    return this._Walk(low);
  }

  private IEnumerable<CodedPacket> _Walk(int key) {
    var (frame, offset) = this._indexCount == 0 ? (0u, (uint)this._firstOffset) : this._Entry(key);
    var at = (int)offset;
    for (; frame < this._frameCount; ++frame) {
      if (at > this._packetEnd - 4)
        throw new InvalidDataException("Truncated MODS frame descriptor.");

      var isKey = this._indexCount == 0 ? frame == 0 : key < this._indexCount && this._Entry(key).Frame == frame;
      if (key < this._indexCount) {
        var next = this._Entry(key);
        if (isKey ? next.Offset != at : next.Offset <= at)
          throw new InvalidDataException("MODS keyframe index disagrees with record boundaries.");
      }

      if (isKey && this._indexCount != 0)
        ++key;

      var descriptor = Read32(this._data.Span, at);
      var size = (int)(descriptor >> 14);
      var payloadAt = at + 4;
      if (size == 0 || size > this._packetEnd - payloadAt)
        throw new InvalidDataException("Truncated or empty MODS frame payload.");
      if (key < this._indexCount && this._Entry(key).Offset < payloadAt + size)
        throw new InvalidDataException("MODS keyframe offset points inside a frame.");

      var blocks = (ushort)(descriptor & 0x3FFF);
      yield return new(0, this._data.Slice(payloadAt, size), frame, frame, 1, isKey,
        ContainerPrivateData: new byte[] { (byte)blocks, (byte)(blocks >> 8) });
      at = payloadAt + size;
    }

    if (this._indexCount == 0)
      throw new InvalidDataException("Missing MODS keyframe table after complete records.");
    if (at != this._packetEnd || key != this._indexCount)
      throw new InvalidDataException("MODS frame count or index disagrees with packet area.");
  }

  private (uint Frame, uint Offset) _Entry(int index) {
    var at = this._indexAt + index * 8;
    return (Read32(this._data.Span, at), Read32(this._data.Span, at + 4));
  }

  internal static uint Read32(ReadOnlySpan<byte> data, int at)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
