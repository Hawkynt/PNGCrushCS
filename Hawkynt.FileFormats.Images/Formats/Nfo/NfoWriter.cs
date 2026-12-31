using System;
using System.IO;
using System.Linq;
using FileFormat.AnsiArt;
using FileFormat.TextMode;

namespace FileFormat.Nfo;

/// <summary>Writes NFO files: plain text, or ANSI art where there are other colours than that of plain text.</summary>
public static class NfoWriter {

  private const byte _Blank = (byte)' ';

  /// <summary>Serialises as CP437 lines that end with CRLF, the scene-standard line ending for NFO files.</summary>
  public static byte[] ToBytes(NfoFile file) {
    var screen = file.Screen;
    ArgumentNullException.ThrowIfNull(screen.Cells);

    using MemoryStream target = new();
    if (screen.Cells.Length == 0) {
      screen.Sauce?.Append(target, 0);
      return target.ToArray();
    }

    AnsiArtWriter.Check(screen, NfoFile.Name);
    if (_NeedsCodes(screen))
      return AnsiArtWriter.ToBytes(screen);

    var longest = 0;
    for (var row = 0; row < screen.RowCount; ++row) {
      byte[] line = [.. screen.Cells.Skip(row * screen.ColumnCount).Take(screen.ColumnCount).Select(static c => c.CodePoint)];
      var used = line.AsSpan().TrimEnd(_Blank);
      target.Write(used);
      target.WriteByte(AnsiArtReader.CarriageReturn);
      target.WriteByte(AnsiArtReader.LineFeed);
      longest = Math.Max(longest, used.Length);
    }

    var sauce = screen.Sauce;
    if (NfoReader.ColumnsOf(sauce, longest) != screen.ColumnCount)
      sauce = (sauce ?? new()) with { DataType = SauceRecord.CharacterDataType, FileType = NfoFile.SauceFileType, TInfo1 = (ushort)screen.ColumnCount };

    sauce?.Append(target, target.Length);
    return target.ToArray();
  }

  /// <summary>Whether plain text would show it in another way, because it has colours or characters that would be a code.</summary>
  private static bool _NeedsCodes(AnsiArtFile screen) {
    for (var i = 0; i < screen.Cells.Length; ++i) {
      var (cell, own) = (screen.Cells[i], screen.TrueColors?[i] ?? default);

      // Nobody sees the colour of a blank.
      if ((cell.Background & 0x0F) != 0 || own.Ground != null || cell.CodePoint != _Blank && (cell.Foreground != NfoFile.LetterColor || cell.Blink || own.Letter != null))
        return true;

      if (cell.CodePoint == AnsiArtReader.Bracket && i % screen.ColumnCount > 0 && screen.Cells[i - 1].CodePoint == AnsiArtReader.Escape)
        return true;
    }

    return false;
  }
}
