using System;
using System.Buffers.Binary;

namespace FileFormat.Dted;

/// <summary>Writes DTED cells.</summary>
public static class DtedWriter {

  /// <summary>Writes a cell with all of its columns, west to east.</summary>
  public static byte[] ToBytes(DtedFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var (width, height) = (file.Width, file.Height);
    var elevations = file.Elevations;
    var columnSize = DtedReader.ColumnOverhead + height * 2;
    var start = file.TapeLabels.Length + DtedHeader.Size;
    var result = new byte[checked(start + width * columnSize + file.TapeTrailer.Length)];
    file.TapeLabels.CopyTo(result, 0);
    file.Header.ToBytes().CopyTo(result, file.TapeLabels.Length);
    file.TapeTrailer.CopyTo(result, result.Length - file.TapeTrailer.Length);

    for (var x = 0; x < width; ++x) {
      var column = result.AsSpan(start + x * columnSize, columnSize);
      column[0] = DtedReader.ColumnSentinel;
      BinaryPrimitives.WriteUInt16BigEndian(column[2..], (ushort)x);
      BinaryPrimitives.WriteUInt16BigEndian(column[4..], (ushort)x);
      for (var i = 0; i < height; ++i) {
        var value = elevations[(height - 1 - i) * width + x];
        BinaryPrimitives.WriteUInt16BigEndian(column[(DtedReader.ColumnHeadSize + i * 2)..], (ushort)(value < 0 ? 0x8000 | -value : value));
      }

      BinaryPrimitives.WriteUInt32BigEndian(column[^4..], DtedReader.Checksum(column[..^4]));
    }

    return result;
  }
}
