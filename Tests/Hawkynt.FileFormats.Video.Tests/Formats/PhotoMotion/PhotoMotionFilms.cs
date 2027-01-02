using System;
using System.Buffers.Binary;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>PhotoMotion chunks and films built field by field, without the writer under test.</summary>
internal static class PhotoMotionFilms {

  public static byte[] Chunk(ushort type, params byte[] data) {
    var chunk = new byte[6 + data.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(chunk, type);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(2), (uint)data.Length);
    data.CopyTo(chunk, 6);
    return chunk;
  }

  public static byte[] Header(params ushort[] fields) {
    var data = new byte[2 * fields.Length];
    for (var i = 0; i < fields.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2 * i), fields[i]);
    return Chunk(0, data);
  }

  /// <summary>
  /// Two films of 4x2 pixels joined as on the discs of 1991: the older header with 20 in front, Digispeech sound beside the
  /// eight-bit one, a second header and palette before the third picture, and a chunk behind the last packet.
  /// </summary>
  public static byte[] Early() => [
    .. Header(20, 10, 19, 4, 2, 20, 21, 0, 2, 32, 32, 32, 5),
    .. Chunk(0x14, 9, 9, 9), .. Chunk(0x15, 128, 130, 126, 128),
    .. Chunk(0x31, 32, 0, 2, 0, 63, 0, 0, 1, 2, 3), .. Chunk(0x02, 32, 33, 32, 33, 33, 33, 32, 32),
    .. Chunk(0x15, 127, 129), .. Chunk(0x05, 5, 0, 1, 1, 0xC0, 0, 1, 32, 33),
    .. Chunk(0x14, 8), .. Header(20, 10, 19, 4, 2, 0, 2, 32, 32, 32, 5),
    .. Chunk(0x31, 33, 0, 1, 0, 0, 0, 63), .. Chunk(0x02, 33, 33, 33, 33, 32, 32, 32, 32),
    .. Chunk(0x14, 7),
  ];
}
