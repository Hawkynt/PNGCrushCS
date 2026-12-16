using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.EligeFx;

/// <summary>Finds an FX frame boundary without expanding its coded pixels.</summary>
internal static class EligeFxFraming {

  internal static int FrameLength(ReadOnlySpan<byte> data) {
    var at = 0;
    while (at < data.Length) {
      var opcode = data[at++];
      switch (opcode) {
        case 0:
          return at;
        case 0x01 or 0x02 or 0x03:
        case 0x11 or 0x12 or 0x13: {
          var countBytes = opcode >= 0x10 ? 2 : 1;
          var encodedCount = _Take(data, ref at, countBytes);
          var count = (countBytes == 1 ? encodedCount[0] : BinaryPrimitives.ReadUInt16LittleEndian(encodedCount)) + 1;
          var operands = (opcode & 0x0F) switch { 1 => count, 2 => 1, _ => 0 };
          _Take(data, ref at, operands);
          break;
        }
        case >= 0x20 and <= 0x23:
        case 0x25:
        case >= 0xC0:
          break;
        case 0x24:
          throw new NotSupportedException("FX update mask framing is not documented sufficiently to identify the next packet.");
        case 0x30: {
          if (at != 1)
            throw new InvalidDataException("FX palette update must start its frame.");
          var range = _Take(data, ref at, 2);
          if (range[1] < range[0])
            throw new InvalidDataException("FX palette range is reversed.");
          _Take(data, ref at, (range[1] - range[0] + 1) * 3);
          break;
        }
        case >= 0x40 and <= 0x7F:
          _Take(data, ref at, (opcode & 0x3F) + 1);
          break;
        case >= 0x80 and <= 0xBF:
          _Take(data, ref at, 1);
          break;
        default:
          throw new InvalidDataException($"Undefined FX frame opcode 0x{opcode:X2}.");
      }
    }

    throw new InvalidDataException("FX frame has no terminator.");
  }

  private static ReadOnlySpan<byte> _Take(ReadOnlySpan<byte> data, ref int at, int length) {
    if (length > data.Length - at)
      throw new InvalidDataException("Truncated FX frame operand.");

    var bytes = data.Slice(at, length);
    at += length;
    return bytes;
  }
}
