using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Packet syntax and native reconstruction shared by both TR20 directions.</summary>
internal static class TrueMotion2RtFormat {

  internal const int HeaderSize = 10;
  internal const int PayloadOffset = HeaderSize + 4;
  // Bound allocation from hostile dimensions, independently of the compressed packet length.
  private const int _MAX_PIXELS = 64 * 1024 * 1024;

  internal readonly record struct Header(int Width, int Height, int DeltaBits, int Step, int Offset);

  internal static ReadOnlySpan<int> Deltas(int bits) => bits switch {
    2 => [5, -7, 36, -36],
    3 => [2, -3, 8, -8, 18, -18, 36, -36],
    4 => [1, -1, 2, -3, 8, -8, 18, -18, 36, -36, 54, -54, 96, -96, 144, -144],
    _ => throw new InvalidDataException($"TR20 delta width {bits} is not 2, 3 or 4."),
  };

  internal static bool ValidSize(int width, int height)
    => width is > 0 and <= ushort.MaxValue && height is > 0 and <= ushort.MaxValue
      && (long)width * height <= _MAX_PIXELS;

  internal static int ChromaSize(int length) => (length + 3) / 4;

  internal static int PayloadBytes(int width, int height, int bits, int step) {
    var count = ((long)width + step - 1) / step * height
      + 2L * ((width / 4 + step - 1) / step) * (height / 4);
    return checked((int)((count * bits + 7) / 8));
  }

  internal static Header ReadHeader(ReadOnlySpan<byte> packet) {
    if (packet.IsEmpty)
      throw new InvalidDataException("TR20 packet has no header.");
    var size = ((packet[0] >> 5) | (packet[0] << 3)) & 127;
    if (size < HeaderSize || packet.Length < size + 1)
      throw new InvalidDataException($"TR20 header length {size} is invalid or truncated.");

    Span<byte> header = stackalloc byte[9];
    for (var i = 0; i < header.Length; ++i)
      header[i] = (byte)(packet[i + 1] ^ packet[i + 2]);

    var bits = header[1];
    if (bits is < 2 or > 4)
      throw new InvalidDataException($"TR20 delta width {bits} is not 2, 3 or 4.");
    var step = header[3] == 0 ? 1 : 2;
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[5..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[7..]);
    if (!ValidSize(width, height))
      throw new InvalidDataException($"TR20 frame size {width}x{height} is invalid or exceeds the allocation limit.");
    // FFmpeg's bound: indices past the packet end read as zero bits, so encoders may drop the tail byte.
    if (((long)width + step - 1) / step * height * bits > packet.Length * 32L)
      throw new InvalidDataException("TR20 delta payload is truncated.");
    var offset = Math.Min(size + 4, packet.Length);

    return new(width, height, bits, step, offset);
  }

  internal static byte[] CreatePacket(int width, int height, int bits, int step) {
    var size = PayloadBytes(width, height, bits, step);
    var packet = new byte[PayloadOffset + size];
    packet[0] = (byte)(((HeaderSize >> 3) | (HeaderSize << 5)) & 255);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(HeaderSize), (uint)size);
    Span<byte> header = [0x11, (byte)bits, 0x05, (byte)(step - 1), 0, 0, 0, 0, 0];
    BinaryPrimitives.WriteUInt16LittleEndian(header[5..], (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[7..], (ushort)width);
    for (var i = HeaderSize - 1; i > 0; --i)
      packet[i] = (byte)(header[i - 1] ^ packet[i + 1]);
    return packet;
  }

  internal static int ReadIndex(ReadOnlySpan<byte> payload, ref int position, int bits) {
    var at = position >> 3;
    var shift = position & 7;
    var word = at < payload.Length ? payload[at] : 0;
    if (shift + bits > 8 && at + 1 < payload.Length)
      word |= payload[at + 1] << 8;
    position += bits;
    return (word >> shift) & ((1 << bits) - 1);
  }

  internal static void WriteIndex(Span<byte> payload, ref int position, int bits, int index) {
    var at = position >> 3;
    var shift = position & 7;
    payload[at] |= (byte)(index << shift);
    if (shift + bits > 8)
      payload[at + 1] |= (byte)(index >> (8 - shift));
    position += bits;
  }

  internal static int Correct(int sample, bool luma)
    => luma ? Math.Clamp(sample + (sample - 128) / 3, 0, 255)
      : unchecked((byte)(sample + (sample - 128) / 8));
}
