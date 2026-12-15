using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Hnm;

/// <summary>Demuxes the two early Cryo HNM generations, retaining palette, frame/control and VOC records.</summary>
/// <remarks>Wire layout from OpenRakis LOGO (Apache-2.0) and MultimediaWiki HNM (1); see hnm01-container-spec.md.
/// No picture or sound decoding is performed. HNM0 timing depends on the game; HNM1 does not state a rate.</remarks>
[FormatMimeType("video/x-cryo-hnm")]
[FormatDetectionPriority(999)]
public sealed class HnmContainer : IVideoContainerReader<HnmContainer> {

  internal static readonly CodecTag Hnm0 = CodecTag.FromCharacters("hnm0");
  internal static readonly CodecTag Hnm1 = CodecTag.FromCharacters("hnm1");
  internal static readonly CodecTag Voc = CodecTag.FromCharacters("VOC ");
  internal const ushort SoundTag = 0x6473;
  private const ushort _PALETTE_TAG = 0x6C70;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _headerSize;
  private readonly bool _versionOne;
  private readonly ReadOnlyMemory<byte> _palette;
  private readonly uint[] _offsets;

  private HnmContainer(ReadOnlyMemory<byte> data, int headerSize, bool versionOne, ReadOnlyMemory<byte> palette, uint[] offsets) {
    this._data = data;
    this._headerSize = headerSize;
    this._versionOne = versionOne;
    this._palette = palette;
    this._offsets = offsets;
  }

  public static string PrimaryExtension => ".hnm";
  public static string[] FileExtensions => [".hnm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (_IsHnm0(header))
      return true;
    if (header.Length < 4 || !IsHnm1Size(BinaryPrimitives.ReadUInt16LittleEndian(header)))
      return null;

    var size = BinaryPrimitives.ReadUInt16LittleEndian(header);
    try {
      var end = 2 + PaletteLength(header[2..Math.Min(header.Length, size)], true);
      // The registry supplies at most 4096 bytes, so the 16 KiB header cannot always be checked in full.
      if (header.Length >= size)
        _ = _ReadOffsets(header[..size], end);
      return true;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static bool _IsHnm0(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[2] == 0x55 && header[3] == 0x56
      && BinaryPrimitives.ReadUInt16LittleEndian(header) is 0x01AA or 0x01B4;

  internal static bool IsHnm1Size(int size) => size is 0x006C or 0x4000;

  public static HnmContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static HnmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 4)
      throw new InvalidDataException("The HNM header is truncated.");

    var size = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var versionOne = !_IsHnm0(data);
    if (versionOne && !IsHnm1Size(size))
      throw new NotSupportedException("The file does not have a known Cryo HNM0 or HNM1 header.");
    if (size > data.Length)
      throw new InvalidDataException("The HNM initial palette/header record is truncated.");

    var paletteLength = PaletteLength(data.AsSpan(2, size - 2), versionOne);
    if (!versionOne)
      return new(data, size, false, data.AsMemory(2, size - 2), []);

    var offsets = _ReadOffsets(data.AsSpan(0, size), 2 + paletteLength);
    return new(data, size, true, data.AsMemory(2, paletteLength), offsets);
  }

  public static HnmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  // Returns the number of bytes through the terminator, not any following padding.
  internal static int PaletteLength(ReadOnlySpan<byte> data, bool versionOne) {
    var at = 0;
    while (at < data.Length) {
      var start = data[at++];
      if (!versionOne && start == 0xFF)
        return at;
      if (at == data.Length)
        break;
      var count = (int)data[at++];
      if (versionOne && start == 0xFF && count == 0xFF)
        return at;
      if (versionOne && count == 0)
        count = 256;
      if (start + count > 256 || count * 3 > data.Length - at)
        throw new InvalidDataException("An HNM palette range extends outside the palette or record.");
      at += count * 3;
    }
    throw new InvalidDataException("The HNM palette has no complete terminator.");
  }

  private static uint[] _ReadOffsets(ReadOnlySpan<byte> header, int at) {
    while (at < header.Length && header[at] == 0xFF)
      ++at;
    var bytes = header.Length - at;
    if (bytes < 8 || bytes % 4 != 0)
      throw new InvalidDataException("HNM1 needs an index of at least two complete offsets.");

    var offsets = new uint[bytes / 4];
    for (var i = 0; i < offsets.Length; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + i * 4)..]);
      if (i == 0 ? offset != 0 : offset <= offsets[i - 1])
        throw new InvalidDataException("The HNM1 index must start at zero and increase.");
      offsets[i] = offset;
    }
    return offsets;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HnmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = new byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)container._headerSize);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = container._versionOne ? Hnm1 : Hnm0,
      Width = 320,
      Height = 200,
      BitsPerPixel = 8,
      DeclaredFrameCount = container._versionOne ? container._offsets.Length - 1 : null,
      CodecPrivateData = container._palette,
      ContainerPrivateData = container._versionOne ? header : container._HasTerminalRecord() ? new byte[2] : ReadOnlyMemory<byte>.Empty,
    };
    return container._versionOne && container._HasSound()
      ? [video, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = Voc }]
      : [video];
  }

  private bool _HasTerminalRecord() {
    var at = this._headerSize;
    while (this._data.Length - at >= 2) {
      var size = BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[at..]);
      if (size == 0)
        return this._data.Length - at == 2;
      if (size < 6 || size > this._data.Length - at)
        return false;
      at += size;
    }
    return false;
  }

  private bool _HasSound() {
    // Sound has no declaration in the header. Inspect only chunk headers, stopping at the first
    // sound record or a damaged superchunk; the lazy packet walk reports damage to the caller.
    for (var i = 0; i < this._offsets.Length - 1; ++i) {
      try {
        var payload = this._Superchunk(i);
        var videoAt = VideoOffset(payload.Span);
        for (var at = 0; at < videoAt;) {
          if (BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[at..]) == SoundTag)
            return true;
          at += BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[(at + 2)..]);
        }
      } catch (InvalidDataException) {
        return false;
      }
    }
    return false;
  }

  private ReadOnlyMemory<byte> _Superchunk(int index) {
    var at = this._headerSize + (long)this._offsets[index];
    var size = (long)this._offsets[index + 1] - this._offsets[index];
    if (size is < 6 or > ushort.MaxValue || at + size > this._data.Length)
      throw new InvalidDataException($"HNM1 superchunk {index} is truncated or has an invalid indexed size.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[(int)at..]) != size)
      throw new InvalidDataException($"HNM1 superchunk {index} disagrees with its index.");
    return this._data.Slice((int)at + 2, (int)size - 2);
  }

  // Walk only the typed prefix. The frame header is not a typed chunk and has no size field.
  internal static int VideoOffset(ReadOnlySpan<byte> payload) {
    var at = 0;
    while (payload.Length - at >= 4) {
      var tag = BinaryPrimitives.ReadUInt16LittleEndian(payload[at..]);
      if ((tag & 0x7000) == 0)
        return at;
      var size = BinaryPrimitives.ReadUInt16LittleEndian(payload[(at + 2)..]);
      if (size < 4 || size > payload.Length - at)
        throw new InvalidDataException("An HNM1 typed chunk exceeds its superchunk.");
      if (tag == _PALETTE_TAG)
        _ = PaletteLength(payload.Slice(at + 4, size - 4), true);
      at += size;
    }
    throw new InvalidDataException("The HNM1 superchunk has no complete video record.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(HnmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    if (!container._versionOne) {
      var at = container._headerSize;
      while (at < container._data.Length) {
        if (container._data.Length - at < 2)
          throw new InvalidDataException("The HNM0 record size is truncated.");
        var size = BinaryPrimitives.ReadUInt16LittleEndian(container._data.Span[at..]);
        if (size == 0 && container._data.Length - at == 2)
          yield break;
        if (size < 6 || size > container._data.Length - at)
          throw new InvalidDataException($"HNM0 record at byte {at} is truncated or has an invalid size.");
        yield return new(0, container._data.Slice(at + 2, size - 2));
        at += size;
      }
      yield break;
    }

    for (var i = 0; i < container._offsets.Length - 1; ++i) {
      var payload = container._Superchunk(i);
      var videoAt = VideoOffset(payload.Span);
      for (var at = 0; at < videoAt;) {
        var size = BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[(at + 2)..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[at..]) == SoundTag)
          yield return new(1, payload.Slice(at + 4, size - 4));
        at += size;
      }
      yield return new(0, payload[videoAt..], ContainerPrivateData: payload[..videoAt]);
    }

    if (container._headerSize + (long)container._offsets[^1] != container._data.Length)
      throw new InvalidDataException("The HNM1 index does not end at the end of the file.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(HnmContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(HnmContainer container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };
}
