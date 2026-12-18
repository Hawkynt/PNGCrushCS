using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Vas;

internal static class VasFrameLayout {

  internal readonly record struct Plane(int PayloadOffset, int CodedSize, int DecodedSize, byte Fill1, byte Fill2, int Method);

  internal static Plane ReadPlane(ReadOnlySpan<byte> data, ref int offset) {
    if (data.Length - offset < 8)
      throw new InvalidDataException("VAS plane header is truncated.");

    // The record size counts its own eight header bytes, as in every original movie.
    var header = data[offset..];
    var recordSize = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (recordSize < 8)
      throw new InvalidDataException("VAS plane record is shorter than its header.");
    if (recordSize > header.Length)
      throw new InvalidDataException("VAS plane payload is truncated.");

    var result = new Plane(offset + 8, recordSize - 8, BinaryPrimitives.ReadUInt16LittleEndian(header[2..]),
      header[4], header[5], BinaryPrimitives.ReadUInt16LittleEndian(header[6..]));
    offset += recordSize;
    return result;
  }

  internal static bool IsIntra(ReadOnlySpan<byte> data) {
    var offset = 0;
    var intra = true;
    try {
      for (var p = 0; p < 4; ++p)
        intra &= ReadPlane(data, ref offset).Method == 0;
      return intra && offset == data.Length;
    } catch (InvalidDataException) {
      // The demuxer still carries opaque indexed windows with unconfirmed plane layouts.
      return false;
    }
  }
}
