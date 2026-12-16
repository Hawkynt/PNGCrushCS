using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cfo;

/// <summary>Chewy: Esc from F5's extracted CFO video, without game-engine command playback.</summary>
[FormatMagicBytes([0x43, 0x46, 0x4F, 0x00])]
public sealed class CfoContainer : IVideoContainerReader<CfoContainer> {

  private const int _HEADER_SIZE = 22;
  private const ushort _VIDEO_SLOT = 0xF1FA;
  private const ushort _COMMAND_SLOT = 0xFAF1;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _offset;
  private readonly ushort _slots;
  private readonly ushort _width;
  private readonly ushort _height;
  private readonly uint _delay;

  private CfoContainer(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < _HEADER_SIZE || !header.StartsWith("CFO\0"u8))
      throw new InvalidDataException("CFO signature or header is missing or truncated.");

    this._slots = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
    this._delay = BinaryPrimitives.ReadUInt32LittleEndian(header[14..]);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
    if (this._width == 0 || this._height == 0 || (long)this._width * this._height > int.MaxValue)
      throw new InvalidDataException("CFO has invalid picture dimensions.");
    if (offset < _HEADER_SIZE || offset > data.Length)
      throw new InvalidDataException("CFO first frame offset is outside the file.");

    this._data = data;
    this._offset = (int)offset;
  }

  public static string PrimaryExtension => ".cfo";
  public static string[] FileExtensions => [".cfo"];

  public static CfoContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static CfoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static CfoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CfoContainer container) => [new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("FLIC"),
    Width = container._width,
    Height = container._height,
    BitsPerPixel = 8,
    TimeBase = new Rational(1, 1000),
    FrameRate = container._delay == 0 ? Rational.Unknown : new Rational(1000, container._delay),
  }];

  public static VideoMetadata Metadata(CfoContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, Streams(container)[0].Codec)] };

  public static IEnumerable<CodedPacket> ReadPackets(CfoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static IEnumerable<CodedPacket> ReadPackets(CfoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var offset = container._offset;
    for (var slot = 0; slot < container._slots; ++slot) {
      if (data.Length - offset < 8)
        throw new InvalidDataException($"CFO slot {slot} has a truncated header.");

      var type = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(offset + 4)..]);
      var count = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(offset + 6)..]);
      if (type is not (_VIDEO_SLOT or _COMMAND_SLOT))
        throw new InvalidDataException($"CFO slot {slot} has unknown type 0x{type:X4}.");

      offset += 8;
      var start = offset;
      var fullPicture = false;
      var fullPalette = false;
      for (var chunk = 0; chunk < count; ++chunk) {
        if (data.Length - offset < 6)
          throw new InvalidDataException($"CFO slot {slot}, subchunk {chunk} has a truncated header.");

        var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[offset..]);
        var chunkType = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(offset + 4)..]);
        var total = type == _COMMAND_SLOT ? (long)size + 6 : size;
        if (total < 6 || total > data.Length - offset)
          throw new InvalidDataException($"CFO slot {slot}, subchunk {chunk} has an invalid or truncated size.");

        if (type == _VIDEO_SLOT) {
          fullPicture |= chunkType is 15 or 16;
          // A single colour packet updating all 256 entries establishes the whole palette.
          if (chunkType == 4 && total >= 778)
            fullPalette |= BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(offset + 6)..]) == 1
              && data.Span[offset + 8] == 0 && data.Span[offset + 9] == 0;
        }
        offset += (int)total;
      }

      if (type == _VIDEO_SLOT) {
        long? timestamp = container._delay == 0 ? null : (long)slot * container._delay;
        yield return new(0, data.Slice(start, offset - start), timestamp, timestamp,
          container._delay == 0 ? null : (long)container._delay, fullPicture && fullPalette);
      }
    }
  }
}
