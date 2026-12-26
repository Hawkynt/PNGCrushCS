using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ZeissCzi;

/// <summary>Reads Carl Zeiss ZEN CZI files (ZISRAW segments).</summary>
public static class ZeissCziReader {

  /// <summary>Every segment starts with a 16-byte id, then 64-bit allocated and used sizes.</summary>
  internal const int SegmentHeaderSize = 32;

  internal static ReadOnlySpan<byte> FileSegmentId => "ZISRAWFILE\0\0\0\0\0\0"u8;
  internal const string DirectoryId = "ZISRAWDIRECTORY";
  internal const string SubBlockId = "ZISRAWSUBBLOCK";
  internal const string MetadataId = "ZISRAWMETADATA";

  /// <summary>Most entries a directory may list; each takes at least 32 bytes, so the file's size bounds it as well.</summary>
  private const int _MAXIMUM_ENTRIES = 1 << 24;

  public static ZeissCziFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CZI file not found.", file.FullName);
    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZeissCziFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static ZeissCziFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  internal static bool HasSignature(ReadOnlySpan<byte> data) => data.Length >= 16 && data[..16].SequenceEqual(FileSegmentId);

  public static ZeissCziFile FromSpan(ReadOnlySpan<byte> data) {
    if (!HasSignature(data) || data.Length < SegmentHeaderSize + 80)
      throw new InvalidDataException("Not a CZI file: the ZISRAWFILE segment is missing.");

    var header = data[SegmentHeaderSize..];
    var major = BinaryPrimitives.ReadInt32LittleEndian(header);
    var minor = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
    var filePart = BinaryPrimitives.ReadInt32LittleEndian(header[48..]);
    var directoryPosition = BinaryPrimitives.ReadInt64LittleEndian(header[52..]);
    var metadataPosition = BinaryPrimitives.ReadInt64LittleEndian(header[60..]);
    if (major != 1)
      throw new NotSupportedException($"CZI version {major}.{minor} is not supported.");
    if (filePart != 0)
      throw new NotSupportedException($"CZI file part {filePart} of a multi-file document cannot be read on its own.");

    var metadata = string.Empty;
    if (metadataPosition > 0) {
      var segment = _Segment(data, metadataPosition, MetadataId);
      if (segment.Length < 256)
        throw new InvalidDataException("CZI metadata segment is truncated.");
      var xmlSize = BinaryPrimitives.ReadInt32LittleEndian(segment);
      if (xmlSize < 0 || xmlSize > segment.Length - 256)
        throw new InvalidDataException("CZI metadata XML runs past its segment.");
      metadata = Encoding.UTF8.GetString(segment.Slice(256, xmlSize));
    }

    if (directoryPosition <= 0)
      throw new InvalidDataException("CZI file has no sub-block directory.");
    var directory = _Segment(data, directoryPosition, DirectoryId);
    if (directory.Length < 128)
      throw new InvalidDataException("CZI sub-block directory is truncated.");
    var count = BinaryPrimitives.ReadInt32LittleEndian(directory);
    if (count < 0 || count > _MAXIMUM_ENTRIES || count > (directory.Length - 128) / 32)
      throw new InvalidDataException($"CZI directory claims {count} entries, more than its segment holds.");

    var blocks = new List<ZeissCziSubBlock>(count);
    var at = 128;
    for (var i = 0; i < count; ++i) {
      var (position, size) = _EntryHeader(directory, at);
      at += size;
      blocks.Add(_SubBlock(data, position));
    }

    return new() { Version = (major, minor), Metadata = metadata, SubBlocks = blocks };
  }

  /// <summary>Reads a directory entry's file position and byte size.</summary>
  private static (long Position, int Size) _EntryHeader(ReadOnlySpan<byte> directory, int at) {
    if (directory.Length - at < 32 || directory[at] != (byte)'D' || directory[at + 1] != (byte)'V')
      throw new InvalidDataException($"CZI directory entry at byte {at} is not a DV entry.");
    var dimensions = BinaryPrimitives.ReadInt32LittleEndian(directory[(at + 28)..]);
    if (dimensions is < 0 or > 64 || directory.Length - at < 32 + dimensions * 20)
      throw new InvalidDataException($"CZI directory entry at byte {at} is truncated.");
    return (BinaryPrimitives.ReadInt64LittleEndian(directory[(at + 6)..]), 32 + dimensions * 20);
  }

  /// <summary>The data of the segment at <paramref name="position"/>, checked to carry the expected id.</summary>
  private static ReadOnlySpan<byte> _Segment(ReadOnlySpan<byte> data, long position, string id) {
    if (position < 0 || position > data.Length - SegmentHeaderSize)
      throw new InvalidDataException($"CZI {id} segment at byte {position} lies past the end of the file.");

    var header = data.Slice((int)position, SegmentHeaderSize);
    var name = Encoding.ASCII.GetString(header[..16]).TrimEnd('\0');
    if (name != id)
      throw new InvalidDataException($"CZI expected a {id} segment at byte {position}, found '{name}'.");

    var allocated = BinaryPrimitives.ReadInt64LittleEndian(header[16..]);
    var used = BinaryPrimitives.ReadInt64LittleEndian(header[24..]);
    var size = used > 0 ? used : allocated;
    var start = position + SegmentHeaderSize;
    if (size < 0 || size > data.Length - start)
      throw new InvalidDataException($"CZI {id} segment at byte {position} runs past the end of the file.");

    return data.Slice((int)start, (int)size);
  }

  private static ZeissCziSubBlock _SubBlock(ReadOnlySpan<byte> data, long position) {
    var segment = _Segment(data, position, SubBlockId);
    if (segment.Length < 16 + 32)
      throw new InvalidDataException($"CZI sub-block at byte {position} is truncated.");

    var metadataSize = BinaryPrimitives.ReadInt32LittleEndian(segment);
    var dataSize = BinaryPrimitives.ReadInt64LittleEndian(segment[8..]);
    var entry = segment[16..];
    if (entry[0] != (byte)'D' || entry[1] != (byte)'V')
      throw new InvalidDataException($"CZI sub-block at byte {position} lacks its DV entry.");

    var pixelType = BinaryPrimitives.ReadInt32LittleEndian(entry[2..]);
    var compression = BinaryPrimitives.ReadInt32LittleEndian(entry[18..]);
    var pyramid = entry[22];
    var count = BinaryPrimitives.ReadInt32LittleEndian(entry[28..]);
    if (count is < 2 or > 64 || entry.Length < 32 + count * 20)
      throw new InvalidDataException($"CZI sub-block at byte {position} has {count} dimensions.");

    var dimensions = new List<ZeissCziDimension>(count);
    for (var i = 0; i < count; ++i) {
      var d = entry.Slice(32 + i * 20, 20);
      var name = Encoding.ASCII.GetString(d[..4]).TrimEnd('\0');
      var start = BinaryPrimitives.ReadInt32LittleEndian(d[4..]);
      var size = BinaryPrimitives.ReadInt32LittleEndian(d[8..]);
      var stored = BinaryPrimitives.ReadInt32LittleEndian(d[16..]);
      if (size < 0 || stored < 0)
        throw new InvalidDataException($"CZI sub-block at byte {position} has a negative {name} size.");
      dimensions.Add(new(name, start, size, stored == 0 ? size : stored));
    }

    // The entry is followed by padding to 256 bytes (or nothing, when the entry is longer), the
    // metadata, the data and the attachments.
    var dataStart = 16L + Math.Max(240, 32 + count * 20);
    if (metadataSize < 0 || dataSize < 0 || dataStart + metadataSize + dataSize > segment.Length)
      throw new InvalidDataException($"CZI sub-block at byte {position} claims more data than its segment holds.");

    return new() {
      PixelType = pixelType,
      Compression = compression,
      PyramidType = pyramid,
      Dimensions = dimensions,
      Metadata = Encoding.UTF8.GetString(segment.Slice((int)dataStart, metadataSize)),
      Data = segment.Slice((int)dataStart + metadataSize, (int)dataSize).ToArray(),
    };
  }
}
