using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.BlackDiamondStr;

internal enum BlackDiamondStrChunkKind {
  Unknown,
  Video,
  Audio,
}

/// <summary>Recognizes the documented Black Diamond STR chunk prefix without inferring packet boundaries.</summary>
/// <remarks>
/// The size field is deliberately opaque until its byte order and extent can be established.
/// See black-diamond-str.md for the evidence and the remaining container requirements.
/// </remarks>
internal static class BlackDiamondStrPrefix {

  private const int _TAG_SIZE = 4;
  private const int _PREFIX_SIZE = 8;
  private const uint _AUDIO_TAG = 0xF7F7F8F8;

  internal static BlackDiamondStrChunkKind GetChunkKind(ReadOnlySpan<byte> prefix) {
    if (prefix.Length < _TAG_SIZE)
      return BlackDiamondStrChunkKind.Unknown;

    if (prefix[.._TAG_SIZE].SequenceEqual("MRFI"u8))
      return BlackDiamondStrChunkKind.Video;

    return BinaryPrimitives.ReadUInt32LittleEndian(prefix) == _AUDIO_TAG
      ? BlackDiamondStrChunkKind.Audio
      : BlackDiamondStrChunkKind.Unknown;
  }

  internal static ReadOnlySpan<byte> ReadSizeField(ReadOnlySpan<byte> prefix) {
    if (prefix.Length < _PREFIX_SIZE)
      throw new InvalidDataException("A Black Diamond STR chunk prefix requires eight bytes.");
    if (GetChunkKind(prefix) == BlackDiamondStrChunkKind.Unknown)
      throw new InvalidDataException("Unrecognized Black Diamond STR chunk tag.");

    return prefix[_TAG_SIZE.._PREFIX_SIZE];
  }
}
