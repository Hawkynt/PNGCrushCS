using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.MachineHunterFmv;

/// <summary>Applies AFMV's skip/run coding to an existing buffer of palette indices.</summary>
/// <remarks>
/// The caller supplies the known picture extent and fills the buffer with the file's background
/// index before applying the first frame. Subsequent frames retain indices where their skips
/// leave them untouched. This operation deliberately assigns no dimensions or colors.
/// </remarks>
public static class MachineHunterFmvFrameCoding {

  /// <summary>Applies one complete coded frame; untouched pixels retain their previous indices.</summary>
  /// <exception cref="InvalidDataException">Malformed framing or an operation outside the buffer.</exception>
  /// <exception cref="ArgumentException">The packet and pixel buffer overlap.</exception>
  public static void Apply(ReadOnlySpan<byte> packet, Span<byte> pixels) {
    if (packet.Overlaps(pixels))
      throw new ArgumentException("Machine Hunter FMV packet and pixel buffer must not overlap.", nameof(pixels));

    // Validate the entire packet and its pixel extent before changing the caller's previous frame.
    if (_Inspect(packet, out var extent) != packet.Length || extent > pixels.Length)
      throw new InvalidDataException("Machine Hunter FMV frame exceeds its packet or destination pixel extent.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
    var source = 8;
    var destination = 0;
    for (uint quad = 0; quad < count; ++quad) {
      var commands = packet.Slice(source, 4);
      source += 4;

      for (var pair = 0; pair < 4; pair += 2) {
        destination += 4 * commands[pair];
        var run = 4 * commands[pair + 1];
        packet.Slice(source, run).CopyTo(pixels.Slice(destination, run));
        source += run;
        destination += run;
      }
    }
  }

  internal static int PacketLength(ReadOnlySpan<byte> data) => _Inspect(data, out _);

  private static int _Inspect(ReadOnlySpan<byte> data, out long extent) {
    if (data.Length < 8)
      throw new InvalidDataException("Truncated Machine Hunter FMV frame header.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (size > (uint)(data.Length - 8))
      throw new InvalidDataException("Truncated Machine Hunter FMV frame payload.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var payload = data.Slice(8, (int)size);
    if (count > (uint)(payload.Length / 4))
      throw new InvalidDataException("Machine Hunter FMV opcode count exceeds its payload.");

    extent = 0;
    var cursor = 0;
    for (uint quad = 0; quad < count; ++quad) {
      if (payload.Length - cursor < 4)
        throw new InvalidDataException("Truncated Machine Hunter FMV opcode quad.");

      var commands = payload.Slice(cursor, 4);
      var literals = 4 * (commands[1] + commands[3]);
      extent += 4L * (commands[0] + commands[1] + commands[2] + commands[3]);
      cursor += 4;
      if (literals > payload.Length - cursor)
        throw new InvalidDataException("Truncated Machine Hunter FMV literal run.");

      cursor += literals;
    }

    if (cursor != payload.Length)
      throw new InvalidDataException("Machine Hunter FMV frame contains bytes outside its opcode quads.");

    return 8 + (int)size;
  }
}
