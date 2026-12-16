using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Cup;

internal static class CupTriLz {

  internal static ReadOnlySpan<byte> ReadChunk(ReadOnlySpan<byte> remaining, out int length) {
    if (remaining.Length < 8)
      throw new InvalidDataException("Truncated CUP command header.");
    var size = BinaryPrimitives.ReadUInt32BigEndian(remaining[4..]);
    if (size < 8 || size > remaining.Length)
      throw new InvalidDataException("Invalid CUP command size.");
    length = (int)size;
    return remaining.Slice(8, length - 8);
  }

  internal static byte[] Expand(ReadOnlySpan<byte> payload) {
    var header = ReadChunk(payload, out var headerLength);
    if (!payload[..4].SequenceEqual("LZHD"u8) || header.Length != 8)
      throw new InvalidDataException("CUP LZSS requires an eight-byte LZHD payload.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x2000)
      throw new NotSupportedException("Unsupported CUP LZSS compression type.");
    var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    if (size is < 8 or > 64 * 1024 * 1024)
      throw new InvalidDataException("CUP LZSS output size is outside supported bounds.");
    payload = payload[headerLength..];
    var data = ReadChunk(payload, out var dataLength);
    if (!payload[..4].SequenceEqual("DATA"u8) || dataLength != payload.Length || data.Length < 8)
      throw new InvalidDataException("Invalid CUP LZSS DATA.");
    var literalOffset = BinaryPrimitives.ReadUInt32LittleEndian(data);
    var referenceOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (literalOffset < 8 || literalOffset > referenceOffset || referenceOffset > data.Length)
      throw new InvalidDataException("Invalid CUP Tri-LZ stream offsets.");

    var flags = data[8..(int)literalOffset];
    var literals = data[(int)literalOffset..(int)referenceOffset];
    var references = data[(int)referenceOffset..];
    // Each flag bit yields at most one 17-byte reference, so a size the flag stream cannot reach
    // is refused before the output buffer is allocated.
    if (size > (long)flags.Length * 8 * 17)
      throw new InvalidDataException("CUP LZSS output size exceeds what its flag stream can produce.");
    var output = new byte[(int)size];
    Span<byte> window = stackalloc byte[4096];
    window.Clear();
    var position = 1;
    var written = 0;
    foreach (var flag in flags) {
      for (var bit = 0; bit < 8; ++bit) {
        if ((flag & (1 << bit)) != 0) {
          if (literals.IsEmpty || written == output.Length)
            throw new InvalidDataException("CUP Tri-LZ literal overruns its stream.");
          var value = literals[0];
          literals = literals[1..];
          output[written++] = value;
          window[position] = value;
          position = (position + 1) & 4095;
          continue;
        }
        if (references.Length < 2)
          throw new InvalidDataException("Truncated CUP Tri-LZ reference.");
        var word = BinaryPrimitives.ReadUInt16LittleEndian(references);
        references = references[2..];
        var source = word & 4095;
        if (source == 0) {
          if (written != output.Length)
            throw new InvalidDataException("CUP Tri-LZ ended before its declared output size.");
          ReadChunk(output, out var commandLength);
          if (commandLength != output.Length || output.AsSpan(0, 4).SequenceEqual("LZSS"u8))
            throw new NotSupportedException("CUP LZSS must wrap one non-LZSS command.");
          return output;
        }
        var count = (word >> 12) + 2;
        if (count > output.Length - written)
          throw new InvalidDataException("CUP Tri-LZ reference overruns its output.");
        for (var i = 0; i < count; ++i) {
          var value = window[(source + i) & 4095];
          output[written++] = value;
          window[position] = value;
          position = (position + 1) & 4095;
        }
      }
    }
    throw new InvalidDataException("CUP Tri-LZ lacks an end marker.");
  }
}
