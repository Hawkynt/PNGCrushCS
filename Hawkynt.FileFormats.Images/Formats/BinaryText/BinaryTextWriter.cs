using System;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.BinaryText;

/// <summary>Writes the memory of text screens.</summary>
public static class BinaryTextWriter {

  public static byte[] ToBytes(BinaryTextFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    ArgumentOutOfRangeException.ThrowIfLessThan(file.ColumnCount, 1);
    TextScreenPainter.CountRows(file.Cells.Length, file.ColumnCount, "Binary Text");

    var sauce = file.Sauce;
    if ((BinaryTextReader.StatedColumns(sauce) ?? BinaryTextReader.ImpliedColumns(file.Cells.Length)) != file.ColumnCount) {
      if (file.ColumnCount % 2 != 0 || file.ColumnCount > BinaryTextFile.MaxColumnCount)
        throw new ArgumentException($"Binary Text has an even number of columns up to {BinaryTextFile.MaxColumnCount}, not {file.ColumnCount}.", nameof(file));

      sauce = (sauce ?? new()) with { DataType = SauceRecord.BinaryTextDataType, FileType = (byte)(file.ColumnCount / 2), TInfo1 = 0 };
    }

    using MemoryStream target = new();
    target.Write(file.Cells);
    sauce?.Append(target, target.Length);
    return target.ToArray();
  }
}
