using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>Writes ANSI art, with a code only where the colours change.</summary>
public static class AnsiArtWriter {

  private const byte _Bright = 8;

  /// <summary>Bytes that do something else than to show a character.</summary>
  internal static ReadOnlySpan<byte> NotCharacters => [AnsiArtReader.Tab, AnsiArtReader.LineFeed, AnsiArtReader.CarriageReturn, AnsiArtReader.EndOfFile];

  public static byte[] ToBytes(AnsiArtFile file) {
    if (file.Pictures is { } pictures)
      return _Animation(file, pictures);

    Check(file, AnsiArtFile.Name);
    var hasBrightGround = _HasBrightGround(file.Cells);

    using MemoryStream target = new();
    target.Write("\e[0m"u8);
    var current = Look.Start;
    byte last = 0;
    for (var row = 0; row < file.RowCount; ++row) {
      var first = row * file.ColumnCount;
      var isLastRow = row == file.RowCount - 1;
      var used = file.ColumnCount;
      while (used > (isLastRow ? 1 : 0) && _IsBlack(file, first + used - 1))
        --used;

      for (var i = first; i < first + used; ++i) {
        _Prepare(target, file.Cells[i], file.TrueColors?[i] ?? default, ref current, last);
        target.WriteByte(last = file.Cells[i].CodePoint);
      }

      // The cursor is on the next row already where the last column was written.
      if (isLastRow || used == file.ColumnCount)
        continue;

      target.WriteByte(AnsiArtReader.CarriageReturn);
      target.WriteByte(last = AnsiArtReader.LineFeed);
    }

    var sauce = _SauceOf(file, hasBrightGround);

    // A few characters and sizes look like an animation where no record says that this is none.
    if (AnsiArtReader.Play(target.GetBuffer().AsSpan(0, (int)target.Length), sauce) != null)
      sauce = (sauce ?? new()) with { DataType = SauceRecord.CharacterDataType, FileType = AnsiArtFile.SauceFileType, TInfo1 = (ushort)file.ColumnCount };

    sauce?.Append(target, target.Length);
    return target.ToArray();
  }

  /// <summary>Writes every picture whole, each from the upper left, so that no picture needs the one before it.</summary>
  private static byte[] _Animation(AnsiArtFile file, IReadOnlyList<AnsiArtPicture> pictures) {
    if (pictures.Count == 0)
      throw new ArgumentException("An animation has at least one picture.", nameof(file));
    if ((long)file.ColumnCount * file.RowCount > AnsiArtPlayer.MaxScreenCells)
      throw new ArgumentException($"The screen of an ANSI animation has at most {AnsiArtPlayer.MaxScreenCells} cells, not {file.ColumnCount}×{file.RowCount}.", nameof(file));

    foreach (var picture in pictures) {
      Check(file with { Cells = picture.Cells, TrueColors = picture.TrueColors }, AnsiArtFile.Name);
      foreach (var cell in picture.Cells)
        if (AnsiArtPlayer.Controls.Contains(cell.CodePoint))
          throw new ArgumentException($"An ANSI animation cannot show character {cell.CodePoint:X2}.", nameof(file));
    }

    var hasBrightGround = _HasBrightGround([.. pictures.SelectMany(static p => p.Cells)]);
    using MemoryStream target = new();
    target.Write("\e[0m\e[2J"u8);
    var current = Look.Start;
    foreach (var picture in pictures) {
      target.Write("\e[H"u8);
      byte last = 0;
      for (var i = 0; i < picture.Cells.Length; ++i) {
        var cell = picture.Cells[i];
        _Prepare(target, cell, picture.TrueColors?[i] ?? default, ref current, last);
        last = cell.CodePoint;

        // A character in the last place would move the screen up.
        if (i < picture.Cells.Length - 1)
          target.WriteByte(last);
        else if (last == ' ' && file.RowCount > 1)
          target.Write("\e[K"u8);
        else {
          target.Write("\e[?7l"u8);
          target.WriteByte(last);
          target.Write("\e[?7h"u8);
        }
      }
    }

    var sauce = (file.Sauce ?? new()) with {
      DataType = SauceRecord.CharacterDataType,
      FileType = AnsiArtFile.SauceAnimationType,
      TInfo1 = (ushort)file.ColumnCount,
      TInfo2 = (ushort)file.RowCount,
    };
    var hasBlinking = pictures.Any(static p => p.Cells.Any(static c => c.Blink));
    (sauce with {
      Flags = hasBrightGround ? sauce.Flags | SauceFlags.NonBlink : hasBlinking ? sauce.Flags & ~SauceFlags.NonBlink : sauce.Flags,
    }).Append(target, target.Length);
    return target.ToArray();
  }

  /// <summary>Whether a ground is bright, which is written as blinking, so that no letter can blink then.</summary>
  private static bool _HasBrightGround(TextCell[] cells) {
    var hasBrightGround = cells.Any(static c => c.Background >= _Bright);
    if (hasBrightGround && cells.Any(static c => c.Blink))
      throw new ArgumentException("ANSI art has either blinking letters or bright grounds.");

    return hasBrightGround;
  }

  /// <summary>Writes the codes that a cell needs before its character.</summary>
  private static void _Prepare(MemoryStream target, TextCell cell, AnsiArtColors colors, ref Look current, byte last) {
    Look wanted = new((byte)(cell.Foreground & 0x0F), (byte)(cell.Background & 0x07), cell.Blink || cell.Background >= _Bright, colors);

    // Nobody sees the colour of a blank.
    if (cell.CodePoint == ' ')
      wanted = wanted with { Letter = current.Letter, Colors = wanted.Colors with { Letter = current.Colors.Letter } };

    // A code between an arrow and a bracket keeps the two from being the start of one.
    _Change(target, current, wanted, isForced: last == AnsiArtReader.Escape && cell.CodePoint == AnsiArtReader.Bracket);
    current = wanted;
  }

  /// <summary>Refuses a screen that is not whole rows, or has characters that text cannot show.</summary>
  internal static void Check(AnsiArtFile file, string format) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    ArgumentOutOfRangeException.ThrowIfLessThan(file.ColumnCount, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(file.ColumnCount, SauceRecord.MaxColumns);
    if (file.RowCount < 1 || file.Cells.Length != (long)file.ColumnCount * file.RowCount || file.TrueColors is { } colors && colors.Length != file.Cells.Length)
      throw new ArgumentException($"{format} has whole rows of cells, not {file.Cells.Length} for {file.ColumnCount}×{file.RowCount}.", nameof(file));

    foreach (var cell in file.Cells)
      if (NotCharacters.Contains(cell.CodePoint))
        throw new ArgumentException($"{format} cannot show character {cell.CodePoint:X2}.", nameof(file));
  }

  /// <summary>The record of the file, with what has to be known to read the text as it was meant.</summary>
  private static SauceRecord? _SauceOf(AnsiArtFile file, bool hasBrightGround) {
    var sauce = file.Sauce;
    if (SauceRecord.ColumnsOfText(sauce, AnsiArtFile.Name) != file.ColumnCount)
      sauce = (sauce ?? new()) with { DataType = SauceRecord.CharacterDataType, FileType = AnsiArtFile.SauceFileType, TInfo1 = (ushort)file.ColumnCount };
    if (hasBrightGround && sauce?.Flags.HasFlag(SauceFlags.NonBlink) != true)
      sauce = (sauce ?? new() { DataType = SauceRecord.CharacterDataType, FileType = AnsiArtFile.SauceFileType, TInfo1 = (ushort)file.ColumnCount }) with {
        Flags = (sauce?.Flags ?? 0) | SauceFlags.NonBlink,
      };
    else if (sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true && file.Cells.Any(static c => c.Blink))
      sauce = sauce with { Flags = sauce.Flags & ~SauceFlags.NonBlink };

    return sauce;
  }

  private static bool _IsBlack(AnsiArtFile file, int index)
    => file.Cells[index] is { CodePoint: (byte)' ' or 0, Background: 0, Blink: false } && file.TrueColors?[index].Ground == null;

  /// <summary>Writes the codes that lead from one look to another.</summary>
  private static void _Change(MemoryStream target, Look state, Look to, bool isForced) {
    List<int> numbers = [];

    // Only a reset switches bright letters and blinking off in every program.
    if ((state.Letter & ~to.Letter & _Bright) != 0 || state.Blinks && !to.Blinks) {
      numbers.Add(0);
      state = Look.Start;
    }

    // Each number takes the colour of 24 bits away from what it sets.
    if ((to.Letter & ~state.Letter & _Bright) != 0) {
      numbers.Add(1);
      state = state with { Colors = state.Colors with { Letter = null } };
    }

    if (to.Blinks && !state.Blinks) {
      numbers.Add(5);
      state = state with { Colors = state.Colors with { Ground = null } };
    }

    if (isForced || ((state.Letter ^ to.Letter) & 7) != 0 || state.Colors.Letter != null && to.Colors.Letter == null) {
      numbers.Add(30 + AnsiArtReader.ColorOrder[to.Letter & 7]);
      state = state with { Colors = state.Colors with { Letter = null } };
    }

    if (state.Ground != to.Ground || state.Colors.Ground != null && to.Colors.Ground == null) {
      numbers.Add(40 + AnsiArtReader.ColorOrder[to.Ground]);
      state = state with { Colors = state.Colors with { Ground = null } };
    }

    if (numbers.Count > 0)
      target.Write(Encoding.ASCII.GetBytes($"\e[{string.Join(';', numbers)}m"));
    if (to.Colors.Ground is { } ground && ground != state.Colors.Ground)
      target.Write(Encoding.ASCII.GetBytes($"\e[0;{ground.Red};{ground.Green};{ground.Blue}t"));
    if (to.Colors.Letter is { } letter && letter != state.Colors.Letter)
      target.Write(Encoding.ASCII.GetBytes($"\e[1;{letter.Red};{letter.Green};{letter.Blue}t"));
  }

  /// <summary>What the codes set: a letter of 16 colours, a ground of 8, blinking and colours of 24 bits.</summary>
  private readonly record struct Look(byte Letter, byte Ground, bool Blinks, AnsiArtColors Colors) {

    /// <summary>After a reset.</summary>
    public static Look Start => new(7, 0, false, default);
  }
}
