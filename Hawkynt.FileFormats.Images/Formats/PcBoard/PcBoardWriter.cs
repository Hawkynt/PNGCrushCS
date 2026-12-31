using System;
using System.IO;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.PcBoard;

/// <summary>Writes display files of PCBoard.</summary>
public static class PcBoardWriter {

  /// <summary>Bytes that do something else than to show a character.</summary>
  internal static ReadOnlySpan<byte> NotCharacters => [PcBoardReader.Tab, PcBoardReader.LineFeed, PcBoardReader.CarriageReturn, PcBoardReader.EndOfFile];

  public static byte[] ToBytes(PcBoardFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    ArgumentOutOfRangeException.ThrowIfLessThan(file.ColumnCount, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(file.ColumnCount, SauceRecord.MaxColumns);
    var rows = TextScreenPainter.CountRows(file.Cells.Length, file.ColumnCount, PcBoardFile.Name);

    using MemoryStream target = new();
    int? attribute = null;
    byte last = 0;
    for (var row = 0; row < rows; ++row) {
      var cells = file.Cells.AsSpan(row * file.ColumnCount * 2, file.ColumnCount * 2);
      var isLastRow = row == rows - 1;
      var used = file.ColumnCount;
      while (used > (isLastRow ? 1 : 0) && _IsBlack(cells[(used * 2 - 2)..]))
        --used;

      for (var i = 0; i < used * 2; i += 2) {
        var (character, wanted) = (cells[i], cells[i + 1]);
        if (NotCharacters.Contains(character))
          throw new ArgumentException($"PCBoard cannot show character {character:X2}.", nameof(file));

        // The first code makes the file known, and one behind an @ or an escape keeps it from being the start of something else.
        if (attribute == null || last is PcBoardReader.At or PcBoardReader.Escape
            || (character == ' ' ? (attribute ^ wanted) >> 4 != 0 : attribute != wanted)) {
          target.Write(Encoding.ASCII.GetBytes($"@X{wanted:X2}"));
          attribute = wanted;
        }

        target.WriteByte(last = character);
      }

      // The cursor is on the next row already where the last column was written.
      if (isLastRow || used == file.ColumnCount)
        continue;

      target.WriteByte(PcBoardReader.CarriageReturn);
      target.WriteByte(last = PcBoardReader.LineFeed);
    }

    var sauce = file.Sauce;
    if (SauceRecord.ColumnsOfText(sauce, PcBoardFile.Name) != file.ColumnCount)
      sauce = (sauce ?? new()) with { DataType = SauceRecord.CharacterDataType, FileType = PcBoardFile.SauceFileType, TInfo1 = (ushort)file.ColumnCount };

    sauce?.Append(target, target.Length);
    return target.ToArray();
  }

  private static bool _IsBlack(ReadOnlySpan<byte> cell) => cell[0] is (byte)' ' or 0 && cell[1] >> 4 == 0;
}
