using System;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.Tundra;

/// <summary>Writes text screens of TUNDRA Draw.</summary>
public static class TundraWriter {

  public static byte[] ToBytes(TundraFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    ArgumentOutOfRangeException.ThrowIfLessThan(file.ColumnCount, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(file.ColumnCount, SauceRecord.MaxColumns);
    if (file.Cells.Length == 0 || file.Cells.Length % file.ColumnCount != 0 || file.Cells.Length > TextScreenPainter.MaxTrueColorCells)
      throw new ArgumentException($"TUNDRA Draw has whole rows and at most {TextScreenPainter.MaxTrueColorCells} cells, not {file.Cells.Length}.", nameof(file));

    using MemoryStream target = new();
    target.Write(TundraFile.Signature);
    CellColor letter = default, ground = default;
    foreach (var cell in file.Cells) {
      var command = 0;
      if (cell.Ground != ground)
        command |= TundraReader.SetGround;

      // Nobody sees the colour of a blank. The first characters look like commands unless they stand behind one.
      if ((cell.Letter != letter && cell.Character != ' ') || (command == 0 && cell.Character is > 0 and <= TundraReader.LastCommand))
        command |= TundraReader.SetLetter;

      if (command != 0)
        target.WriteByte((byte)command);

      target.WriteByte(cell.Character);
      if ((command & TundraReader.SetLetter) != 0)
        _Put(target, letter = cell.Letter);
      if ((command & TundraReader.SetGround) != 0)
        _Put(target, ground = cell.Ground);
    }

    var sauce = file.Sauce;
    if (SauceRecord.ColumnsOfText(sauce, TundraFile.Name) != file.ColumnCount)
      sauce = (sauce ?? new()) with { DataType = SauceRecord.CharacterDataType, FileType = TundraFile.SauceFileType, TInfo1 = (ushort)file.ColumnCount };

    sauce?.Append(target, target.Length);
    return target.ToArray();
  }

  private static void _Put(MemoryStream target, CellColor color) => target.Write([0, color.Red, color.Green, color.Blue]);
}
