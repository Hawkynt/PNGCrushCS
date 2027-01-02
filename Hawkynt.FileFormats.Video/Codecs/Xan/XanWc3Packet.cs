using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Xan;

/// <summary>What a picture packet of Wing Commander III holds: palettes to add, the number of the one to show, and the picture.</summary>
internal readonly record struct XanWc3Packet(IReadOnlyList<ReadOnlyMemory<byte>> Palettes, uint? Shot, ReadOnlyMemory<byte> Picture) {

  /// <summary>Bytes of a chunk before its data: name and size.</summary>
  public const int ChunkHeaderSize = 8;

  /// <summary>Takes the chunks of a packet apart.</summary>
  public static XanWc3Packet Parse(ReadOnlyMemory<byte> packet) {
    List<ReadOnlyMemory<byte>> palettes = [];
    uint? shot = null;
    while (packet.Length >= ChunkHeaderSize) {
      var name = packet.Span[..4];
      var size = BinaryPrimitives.ReadUInt32BigEndian(packet.Span[4..]);
      if (size > packet.Length - ChunkHeaderSize)
        break;

      var data = packet.Slice(ChunkHeaderSize, (int)size);
      if (name.SequenceEqual("VGA "u8))
        return new(palettes, shot, data);

      if (name.SequenceEqual("PALT"u8) && data.Length == XanPalette.Size)
        palettes.Add(data);
      else if (name.SequenceEqual("SHOT"u8) && data.Length == 4)
        shot = BinaryPrimitives.ReadUInt32LittleEndian(data.Span);
      else
        throw new InvalidDataException("A packet of Wing Commander III holds a chunk that does not belong to pictures.");

      packet = packet[Math.Min(packet.Length, ChunkHeaderSize + data.Length + (data.Length & 1))..];
    }

    throw new InvalidDataException("A packet of Wing Commander III holds no complete picture.");
  }

  /// <summary>The palettes of a stream's configuration, as they are stored.</summary>
  public static IReadOnlyList<ReadOnlyMemory<byte>> PalettesOf(MediaStreamInfo stream) {
    var all = stream.CodecPrivateData;
    if (all.Length % XanPalette.Size != 0 || all.Length > XanPalette.Most * XanPalette.Size)
      throw new InvalidDataException($"The configuration of a Wing Commander III stream is up to {XanPalette.Most} palettes of {XanPalette.Size} bytes, not {all.Length} bytes.");

    var palettes = new ReadOnlyMemory<byte>[all.Length / XanPalette.Size];
    for (var i = 0; i < palettes.Length; ++i)
      palettes[i] = all.Slice(i * XanPalette.Size, XanPalette.Size);

    return palettes;
  }

  /// <summary>Appends the chunk that chooses a palette.</summary>
  public static void WriteShot(Stream output, uint palette) {
    Span<byte> number = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(number, palette);
    WriteChunk(output, "SHOT"u8, number);
  }

  /// <summary>Appends one chunk with its padding.</summary>
  public static void WriteChunk(Stream output, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(size, (uint)data.Length);
    output.Write(name);
    output.Write(size);
    output.Write(data);
    if ((data.Length & 1) != 0)
      output.WriteByte(0);
  }
}
