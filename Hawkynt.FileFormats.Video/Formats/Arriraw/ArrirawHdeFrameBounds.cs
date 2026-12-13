using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace FileFormat.Arriraw;

/// <summary>Verifies the boundary of a direct RDD 51 HDE bitstream without interpreting its groups.</summary>
internal static class ArrirawHdeFrameBounds {
  private const int _GLOBAL_HEADER_SIZE = 13;
  private const int _PLANE_SIZE = 10;
  private const int _ROW_HEADER_SIZE = 8;
  // RDD 51:2020 table 6; masks are defined by the wire format, not a particular decoder.
  private static ReadOnlySpan<ulong> _ParityMasks => [
    0xFFFFFFFE00000040UL, 0xFFFF0001FFFC0020UL, 0xFF00FF01FE03F810UL,
    0xF0F0F0F1E1E3C708UL, 0xCCCCCCCD999B3684UL, 0xAAAAAAAB5556AD82UL,
    0xFFFFFFFFFFFFFFFFUL,
  ];

  internal static void Validate(ReadOnlySpan<byte> data, uint width, uint height) {
    if (data.Length < 4)
      throw new InvalidDataException("Truncated ARX image data.");
    if (!data[..4].SequenceEqual("HDE0"u8))
      throw new NotSupportedException("ARX image data is not a direct RDD 51 HDE0 bitstream at its declared offset.");
    if (data.Length < _GLOBAL_HEADER_SIZE)
      throw new InvalidDataException("Truncated HDE bitstream header.");
    if (data[4] != 1 || data[9] != 0 || data[10] != 4 || data[11] > 1 || data[12] != 1)
      throw new NotSupportedException("ARX direct HDE requires version 1, raster groups and four Bayer planes.");
    if ((width & 1) != 0 || (height & 1) != 0)
      throw new NotSupportedException("ARX direct HDE requires even stored Bayer dimensions.");
    var position = _GLOBAL_HEADER_SIZE + 4 * _PLANE_SIZE;
    if (data.Length < position)
      throw new InvalidDataException("Truncated HDE plane descriptors.");
    for (var i = 0; i < 4; ++i) {
      var plane = data.Slice(_GLOBAL_HEADER_SIZE + i * _PLANE_SIZE, _PLANE_SIZE);
      if (plane[9] != 12)
        throw new NotSupportedException("ARX direct HDE supports only 12-bit legacy Bayer planes.");
      if (BinaryPrimitives.ReadUInt32BigEndian(plane[1..]) != width / 2 ||
          BinaryPrimitives.ReadUInt32BigEndian(plane[5..]) != height / 2)
        throw new InvalidDataException("HDE plane geometry differs from the ARX frame header.");
    }

    var rowCount = 2L * height;
    if (rowCount > (data.Length - position) / (_ROW_HEADER_SIZE + 1))
      throw new InvalidDataException("HDE image cannot contain its declared number of rows.");
    for (long index = 0; index < rowCount; ++index) {
      if (data.Length - position < _ROW_HEADER_SIZE)
        throw new InvalidDataException("Truncated HDE row header.");
      var row = data.Slice(position, _ROW_HEADER_SIZE);
      if (!row[..2].SequenceEqual("RO"u8) || BinaryPrimitives.ReadUInt16BigEndian(row[2..]) != (ushort)(index & 0xFFFF))
        throw new InvalidDataException("Invalid HDE row marker or index.");
      var word = BinaryPrimitives.ReadUInt64BigEndian(row);
      foreach (var mask in _ParityMasks)
        if ((BitOperations.PopCount(word & mask) & 1) != 0)
          throw new InvalidDataException("Invalid HDE row header parity.");

      var size = row[4] << 16 | row[5] << 8 | row[6];
      position += _ROW_HEADER_SIZE;
      if (size == 0 || size > data.Length - position)
        throw new InvalidDataException("HDE row extends outside its declared image interval.");
      position += size;
    }
    if (position != data.Length)
      throw new InvalidDataException("The HDE bitstream does not consume the declared ARX image interval.");
  }
}
