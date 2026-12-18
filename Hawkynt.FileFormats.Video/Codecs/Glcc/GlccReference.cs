using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// One Giga Link Video Codec packet: a pointer to the bytes of one frame in an external media file.
/// </summary>
/// <remarks>
/// Twenty-eight bytes, little-endian: the media file's GUID (16), the frame's offset in that file
/// (64 bits) and its length (32 bits). The vendor's capture program writes exactly this and states
/// twenty-eight as the stream's suggested buffer size; the vendor's decoder reads no further.
/// </remarks>
/// <param name="MediaFile">The GUID a catalog file maps to the media file's path.</param>
/// <param name="Offset">Where the frame starts in the media file.</param>
/// <param name="Length">How many bytes the frame takes.</param>
public readonly record struct GlccReference(Guid MediaFile, ulong Offset, uint Length) {

  /// <summary>The size of one reference record.</summary>
  public const int Size = 28;

  /// <summary>Reads a reference from the start of a packet.</summary>
  public static GlccReference Parse(ReadOnlySpan<byte> packet) {
    if (packet.Length < Size)
      throw new InvalidDataException(
        $"A Giga Link Video Codec (GLCC) packet carries {packet.Length} byte(s); a reference record is {Size}.");

    return new(
      new Guid(packet[..16]),
      BinaryPrimitives.ReadUInt64LittleEndian(packet[16..]),
      BinaryPrimitives.ReadUInt32LittleEndian(packet[24..]));
  }

  /// <summary>The record as the capture program writes it.</summary>
  public byte[] ToArray() {
    var bytes = new byte[Size];
    this.MediaFile.TryWriteBytes(bytes);
    BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), this.Offset);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), this.Length);
    return bytes;
  }
}
