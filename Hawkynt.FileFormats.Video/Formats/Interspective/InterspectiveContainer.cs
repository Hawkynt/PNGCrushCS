using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Interspective;

/// <summary>Demuxes Interspective cutscenes into their original intra and predicted pictures.</summary>
[FormatMimeType("video/x-interspective")]
[FormatDetectionPriority(999)]
public sealed class InterspectiveContainer : IVideoContainerReader<InterspectiveContainer> {

  private const int _BLOCK_HEADER = 6;
  private const int _PICTURE_HEADER = 2;
  internal const int MaximumProbeSize = _BLOCK_HEADER + _PICTURE_HEADER + ushort.MaxValue;
  internal const string CodecId = "guilty";

  private readonly ReadOnlyMemory<byte> _data;
  private InterspectiveContainer(ReadOnlyMemory<byte> data) => this._data = data;

  public static string PrimaryExtension => ".dat";
  public static string[] FileExtensions => [".dat"];

  // DAT is a generic suffix; even the probe requires the documented geometry and a complete,
  // structurally valid first intra picture. The registry extends its bounded probe when necessary.
  internal static bool HasHeader(ReadOnlySpan<byte> header) {
    if (header.Length < 12 || !InterspectivePicture.HasDimensions(header[8..]))
      return false;
    var size = BinaryPrimitives.ReadUInt32LittleEndian(header);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
    var firstSize = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    if (count == 0 || firstSize < InterspectivePicture.MinimumIntraSize)
      return false;
    // The block size counts the bytes after the six-byte block header.
    var minimum = 2 + firstSize + (count - 1) * 4;
    return size >= minimum && (count != 1 || size == minimum);
  }

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!HasHeader(header))
      return false;
    var firstSize = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    if (header.Length - 8 < firstSize)
      return false;
    try {
      InterspectivePicture.ReadIntra(header.Slice(8, firstSize), Span<byte>.Empty);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(header);
      var count = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
      var at = _BLOCK_HEADER;
      for (var i = 0; i < count; ++i) {
        // Running out of bytes inside the block is a bounded probe or a truncated file; the pictures
        // that are present must still end where the block size says.
        if (header.Length - at < _PICTURE_HEADER)
          return header.Length - _BLOCK_HEADER < size;
        var length = BinaryPrimitives.ReadUInt16LittleEndian(header[at..]);
        at += _PICTURE_HEADER;
        if (length < 2 || at + length > (long)size + _BLOCK_HEADER)
          return false;
        if (length > header.Length - at)
          return header.Length - _BLOCK_HEADER < size;
        at += length;
      }
      return at == (long)size + _BLOCK_HEADER;
    } catch (InvalidDataException) {
      return false;
    }
  }

  public static InterspectiveContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static InterspectiveContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!HasHeader(data))
      throw new InvalidDataException("Invalid Interspective first block header.");
    return new(data);
  }

  public static InterspectiveContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(InterspectiveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = CodecId,
      Width = InterspectivePicture.Width, Height = InterspectivePicture.Height, BitsPerPixel = 8,
    }];
  }

  public static VideoMetadata Metadata(InterspectiveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, CodecTag.None)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(InterspectiveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = 0;
    while (at < data.Length) {
      var start = at;
      if (data.Length - at < _BLOCK_HEADER)
        throw new InvalidDataException("Truncated Interspective block header.");
      var header = data.Slice(at, _BLOCK_HEADER);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(header.Span);
      var count = BinaryPrimitives.ReadUInt16LittleEndian(header.Span[4..]);
      if (count == 0 || size < 2)
        throw new InvalidDataException("Invalid Interspective block size or picture count.");
      at += _BLOCK_HEADER;
      // The size counts the bytes after the block header (GBG_F04.DAT, na_game_tool); it is checked
      // against the pictures, never used unchecked to slice or allocate.
      var end = start + _BLOCK_HEADER + (long)size;
      for (var i = 0; i < count; ++i) {
        if (data.Length - at < _PICTURE_HEADER || at + 2L > end)
          throw new InvalidDataException("Truncated Interspective picture header.");
        var length = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]);
        at += _PICTURE_HEADER;
        if (length < 2 || length > data.Length - at || at + (long)length > end)
          throw new InvalidDataException("Interspective picture extends past its block or file.");

        var payload = data.Slice(at, length);
        if (i == 0 && !InterspectivePicture.HasDimensions(payload.Span))
          throw new InvalidDataException("Interspective block does not start with a 320x200 intra picture.");
        at += length;
        if (i == count - 1 && at != end)
          throw new InvalidDataException("Interspective block length disagrees with its picture count.");

        yield return new(0, payload, IsKeyFrame: i == 0,
          ContainerPrivateData: i == 0 ? header : ReadOnlyMemory<byte>.Empty);
      }
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(InterspectiveContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];
}
