using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.KnowledgeAdventure;

/// <summary>Extracts the named members of the documented LzH3 archive subset.</summary>
/// <remarks>
/// This is archive framing, not video packet framing. See knowledge-adventure-mov-spec.md
/// for the evidence and the limits of the supported subset.
/// </remarks>
internal static class Lzh3Archive {

  private const int _FIXED_HEADER_SIZE = 64;
  private const int _MEMBER_RECORD_SIZE = 8;
  private const int _MAX_SUPPORTED_MEMBERS = 8;

  internal sealed record Member(byte[] Name, byte[] Data);

  internal static Member[] Extract(ReadOnlySpan<byte> data) {
    if (data.Length < _FIXED_HEADER_SIZE || !data[..4].SequenceEqual("LzH3"u8))
      throw new InvalidDataException("A complete LzH3 archive header is required.");

    var declaredCount = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    if (declaredCount is 0 or > _MAX_SUPPORTED_MEMBERS)
      throw new InvalidDataException($"LzH3 member count {declaredCount} is outside the supported subset.");

    var count = (int)declaredCount;
    var at = _FIXED_HEADER_SIZE + count * _MEMBER_RECORD_SIZE;
    if (at > data.Length)
      throw new InvalidDataException("Truncated LzH3 member directory.");

    var names = new byte[count][];
    var contents = new ArrayBufferWriter<byte>[count];
    for (var i = 0; i < count; ++i) {
      var remaining = data[at..];
      var terminator = remaining.IndexOf((byte)0);
      if (terminator < 0)
        throw new InvalidDataException($"LzH3 member {i} has no name terminator.");

      names[i] = remaining[..terminator].ToArray();
      contents[i] = new();
      at += terminator + 1;
    }

    while (at < data.Length) {
      var remaining = data[at..];
      if (remaining.Length < 3)
        throw new InvalidDataException("Truncated LzH3 fragment prefix.");

      var lengthCode = BinaryPrimitives.ReadUInt16LittleEndian(remaining[1..]);
      if (lengthCode == 0)
        break;

      var selector = remaining[0];
      var payloadLength = lengthCode + 1;
      const int prefixLength = 5;
      if (selector >= count || remaining.Length - prefixLength < payloadLength)
        throw new InvalidDataException($"Invalid LzH3 fragment at offset {at}.");

      contents[count - 1 - selector].Write(remaining.Slice(prefixLength, payloadLength));
      at += prefixLength + payloadLength;
    }

    var members = new Member[count];
    for (var i = 0; i < count; ++i)
      members[i] = new(names[i], contents[i].WrittenSpan.ToArray());

    return members;
  }
}
