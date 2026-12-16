using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.IkarionMvi;

/// <summary>Read-only framing of Ikarion's VR6MVI and MVI2 game movies.</summary>
/// <remarks>
/// The coded records remain opaque, including palette and codebook updates. MVI1 audio
/// interleave is refused; MVI2 audio remains embedded in the original combined record.
/// See SPEC.md for the documented subset and provenance.
/// </remarks>
[FormatMimeType("video/x-ikarion-mvi")]
public sealed class IkarionMviContainer : IVideoContainerReader<IkarionMviContainer> {

  private const int _MVI2_HEADER_SIZE = 18;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _isMvi2;
  private readonly ushort _version;

  private IkarionMviContainer(ReadOnlyMemory<byte> data, bool isMvi2, ushort version) {
    this._data = data;
    this._isMvi2 = isMvi2;
    this._version = version;
  }

  public static string PrimaryExtension => ".mvi";
  public static string[] FileExtensions => [".mvi"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length >= 8 && header[..6].SequenceEqual("VR6MVI"u8))
      return BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) is 0x302 or 0x310 ? true : null;

    return header.Length >= 16 && header[..4].SequenceEqual("MVI2"u8)
      && BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) == 0x101
      && header.Slice(12, 4).SequenceEqual(new byte[] { 5, 5, 5, 12 }) ? true : null;
  }

  public static IkarionMviContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static IkarionMviContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static IkarionMviContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static IkarionMviContainer _Open(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length >= 4 && header[..4].SequenceEqual("MVI2"u8)) {
      if (header.Length < _MVI2_HEADER_SIZE)
        throw new InvalidDataException("Truncated Ikarion MVI2 header.");

      if (MatchesSignature(header) != true || header[16] != 2 || header[17] != 2)
        throw new NotSupportedException("Unsupported Ikarion MVI2 version, component depths or tile geometry.");

      if (header[10] == 0 || header[11] == 0 || _U16(header, 8) == 0)
        throw new InvalidDataException("Ikarion MVI2 declares zero dimensions or frame interval.");

      if (_U16(header, 6) * 4 > header.Length - _MVI2_HEADER_SIZE)
        throw new InvalidDataException("Truncated Ikarion MVI2 frame size table.");

      return new(data, true, 0x101);
    }

    if (header.Length >= 6 && header[..6].SequenceEqual("VR6MVI"u8)) {
      if (header.Length < 8)
        throw new InvalidDataException("Truncated Ikarion MVI1 header.");

      if (MatchesSignature(header) != true)
        throw new NotSupportedException("Unsupported Ikarion MVI1 version.");

      return new(data, false, _U16(header, 6));
    }

    throw new NotSupportedException("Not an Ikarion MVI movie.");
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(IkarionMviContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    if (!container._isMvi2)
      return [new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("mvi1"),
        BitsPerPixel = 8,
      }];

    var interval = _U16(header, 8);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mvi2"),
      Width = header[10] * 64,
      Height = header[11] * 64,
      TimeBase = new(interval, 1000),
      FrameRate = new(1000, interval),
      DeclaredFrameCount = _U16(header, 6),
    }];
  }

  public static VideoMetadata Metadata(IkarionMviContainer container) {
    var stream = Streams(container)[0];
    return new() { Streams = [new(0, MediaStreamKind.Video, stream.Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(IkarionMviContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._isMvi2 ? _ReadMvi2(container._data) : _ReadMvi1(container._data, container._version);
  }

  public static IEnumerable<CodedPacket> ReadPackets(IkarionMviContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static IEnumerable<CodedPacket> _ReadMvi2(ReadOnlyMemory<byte> data) {
    var count = _U16(data.Span, 6);
    var offset = _MVI2_HEADER_SIZE + count * 4;
    for (var index = 0; index < count; ++index) {
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(_MVI2_HEADER_SIZE + index * 4, 4));
      var frame = _Frame(data, ref offset, size);
      yield return new(0, frame, PresentationTimestamp: index, DecodeTimestamp: index, Duration: 1);
    }

    if (offset != data.Length)
      throw new InvalidDataException("Unexpected bytes after the Ikarion MVI2 frame table's records.");
  }

  private static IEnumerable<CodedPacket> _ReadMvi1(ReadOnlyMemory<byte> data, ushort version) {
    var offset = 8;
    var blockHeaderSize = version == 0x310 ? 8 : 6;
    while (offset < data.Length) {
      if (data.Length - offset < blockHeaderSize)
        throw new InvalidDataException("Truncated Ikarion MVI1 block header.");

      var count = _U16(data.Span, offset);
      var audioBuffers = _U16(data.Span, offset + 2);
      if (audioBuffers != 0 || (version == 0x310 && (data.Span[offset + 4] != 0 || data.Span[offset + 5] != 0)))
        throw new NotSupportedException("Ikarion MVI1 interleaved or prebuffered audio framing is not supported.");

      var tableSize = _U16(data.Span, offset + blockHeaderSize - 2);
      offset += blockHeaderSize;
      if (tableSize > data.Length - offset || count > tableSize)
        throw new InvalidDataException("Truncated Ikarion MVI1 frame size table.");

      var table = data.Slice(offset, tableSize);
      offset += tableSize;
      var cursor = 0;
      for (var index = 0; index < count; ++index) {
        var size = _ReadSize(table.Span, ref cursor);
        var frame = _Frame(data, ref offset, size);
        if ((frame.Span[0] & 1) != 0)
          throw new NotSupportedException("Ikarion MVI1 audio-bearing frames are not supported.");

        yield return new(0, frame);
      }

      if (cursor != table.Length)
        throw new InvalidDataException("Unexpected bytes in the Ikarion MVI1 frame size table.");
    }
  }

  private static uint _ReadSize(ReadOnlySpan<byte> table, ref int cursor) {
    uint size = 0;
    for (var shift = 0; shift <= 28; shift += 7) {
      if (cursor == table.Length)
        throw new InvalidDataException("Truncated Ikarion MVI1 variable-length frame size.");

      var part = table[cursor++];
      if (shift == 28 && part > 15)
        throw new InvalidDataException("Ikarion MVI1 frame size overflows 32 bits.");

      size |= (uint)(part & 127) << shift;
      if ((part & 128) == 0)
        return size;
    }

    throw new InvalidDataException("Invalid Ikarion MVI1 variable-length frame size.");
  }

  private static ReadOnlyMemory<byte> _Frame(ReadOnlyMemory<byte> data, ref int offset, uint size) {
    if (size == 0 || size > (uint)(data.Length - offset))
      throw new InvalidDataException("Invalid or truncated Ikarion MVI frame record.");

    var frame = data.Slice(offset, (int)size);
    offset += (int)size;
    return frame;
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
}
