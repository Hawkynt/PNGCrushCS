using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.KnowledgeAdventure;

/// <summary>Locates the first compressed frame in the documented LzH2 header subset.</summary>
/// <remarks>This does not interpret frame contents, timing or the subsequent frame chain.</remarks>
internal static class Lzh2FrameLocation {

  private const int _HEADER_SIZE = 34;
  private const int _INDEX_ENTRY_SIZE = 6;
  private const int _INDEXED_FLAG = 0x80;

  internal static Range FirstFrame(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE || !data[..4].SequenceEqual("LzH2"u8))
      throw new InvalidDataException("A complete LzH2 fixed header is required.");

    var flags = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]);
    var firstSize = BinaryPrimitives.ReadUInt16LittleEndian(data[30..]);
    var headerEnd = _HEADER_SIZE + extraLength;
    if (headerEnd > data.Length)
      throw new InvalidDataException("Truncated LzH2 extra header.");

    if (firstSize != 0)
      return _CheckedRange(data.Length, headerEnd, firstSize);

    if ((flags & _INDEXED_FLAG) == 0)
      throw new NotSupportedException("LzH2 first-frame size is zero without the documented index flag.");

    if (data.Length - headerEnd < _INDEX_ENTRY_SIZE)
      throw new InvalidDataException("Truncated LzH2 first index entry.");

    var entry = data[headerEnd..];
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
    var size = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
    if (offset < headerEnd + _INDEX_ENTRY_SIZE || offset > int.MaxValue || size <= 16)
      throw new InvalidDataException("Invalid LzH2 first index entry.");

    return _CheckedRange(data.Length, (int)offset, size);
  }

  private static Range _CheckedRange(int totalLength, int offset, int size) {
    if (offset > totalLength || size > totalLength - offset)
      throw new InvalidDataException("Truncated LzH2 first frame.");

    return new Range(offset, offset + size);
  }
}
