using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Usm;

internal readonly record struct UsmChunk(string Tag, byte Channel, byte Type, uint Time, uint Rate,
  ReadOnlyMemory<byte> Payload, int Next, int Padding, ReadOnlyMemory<byte> StoredPayload) {

  internal static UsmChunk Read(ReadOnlyMemory<byte> data, int at) {
    if (at > data.Length - 32)
      throw new InvalidDataException($"USM chunk header at {at} is truncated.");
    var header = data.Span.Slice(at, 32);
    var size = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
    var offset = header[9];
    var padding = BinaryPrimitives.ReadUInt16BigEndian(header[10..]);
    if (offset < 24 || size < offset + padding || size > data.Length - at - 8)
      throw new InvalidDataException($"USM chunk at {at} has invalid size, offset, padding or is truncated.");
    return new(Encoding.ASCII.GetString(header[..4]), header[12], (byte)(header[15] & 3),
      BinaryPrimitives.ReadUInt32BigEndian(header[16..]), BinaryPrimitives.ReadUInt32BigEndian(header[20..]),
      data.Slice(at + 8 + offset, (int)size - offset - padding), at + 8 + (int)size, padding, data.Slice(at + 8 + offset, (int)size - offset));
  }

  internal static void Write(Stream output, string tag, byte channel, byte type, uint time, uint rate,
    ReadOnlySpan<byte> payload, int alignment = 32) {
    var padding = (int)((alignment - (32L + payload.Length) % alignment) % alignment);
    Span<byte> header = stackalloc byte[32];
    header.Clear();
    Encoding.ASCII.GetBytes(tag, header[..4]);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], checked((uint)(24L + payload.Length + padding)));
    header[9] = 24;
    BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)padding);
    header[12] = channel;
    header[15] = type;
    BinaryPrimitives.WriteUInt32BigEndian(header[16..], time);
    BinaryPrimitives.WriteUInt32BigEndian(header[20..], rate);
    output.Write(header);
    output.Write(payload);
    if (padding != 0)
      output.Write(new byte[padding]);
  }
}
