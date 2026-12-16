using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Vas;

/// <summary>Decodes a VAS plane's RLE payload independently of frame framing and palette interpretation.</summary>
public static class VasPlaneRle {

  /// <summary>Decodes an exact payload into an exact plane; method 1 updates the previous plane in place.</summary>
  /// <remarks>Discard the destination after a malformed-payload exception. The delta opcode polarity
  /// follows the documented operation order and has not been independently verified.</remarks>
  public static void Decode(int method, ReadOnlySpan<byte> payload, Span<byte> plane, byte fill1, byte fill2) {
    if (method is not (0 or 1))
      throw new NotSupportedException($"VAS compression method {method} is not documented.");

    var input = 0;
    var output = 0;
    while (input < payload.Length) {
      if (method == 0) {
        var opcode = payload[input++];
        var count = (opcode & 63) + 1;
        var target = _Destination(plane, output, count);
        switch (opcode >> 6) {
          case 0:
            target.Fill(_Take(payload, ref input, 1)[0]);
            break;
          case 1:
            target.Fill(fill1);
            break;
          case 2:
            target.Fill(fill2);
            break;
          case 3:
            _Take(payload, ref input, count).CopyTo(target);
            break;
        }
        output += count;
      } else {
        var opcode = BinaryPrimitives.ReadUInt16LittleEndian(_Take(payload, ref input, 2));
        var count = (opcode & 0x7FFF) + 1;
        var target = _Destination(plane, output, count);
        if ((opcode & 0x8000) != 0) {
          var delta = _Take(payload, ref input, count);
          for (var i = 0; i < count; ++i)
            target[i] ^= delta[i];
        }
        output += count;
      }
    }

    if (output != plane.Length)
      throw new InvalidDataException("VAS RLE payload does not cover the declared plane.");
  }

  private static Span<byte> _Destination(Span<byte> plane, int offset, int count) {
    if (count > plane.Length - offset)
      throw new InvalidDataException("VAS RLE run exceeds the declared plane size.");

    return plane.Slice(offset, count);
  }

  private static ReadOnlySpan<byte> _Take(ReadOnlySpan<byte> payload, ref int offset, int count) {
    if (count > payload.Length - offset)
      throw new InvalidDataException("VAS RLE opcode or operand is truncated.");

    var result = payload.Slice(offset, count);
    offset += count;
    return result;
  }
}
