using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.TheDrawFont;

/// <summary>What the letters of a font are made of.</summary>
public enum TheDrawFontType : byte {

  /// <summary>Parts of a line, for which a style has the characters.</summary>
  Outline = 0,

  /// <summary>Characters without a colour.</summary>
  Block = 1,

  /// <summary>Characters with a colour each.</summary>
  Color = 2,
}

/// <summary>One font of a file. See SPEC.md.</summary>
public sealed record TheDrawFont {

  /// <summary>The first character that can have a letter.</summary>
  public const char FirstCharacter = '!';

  /// <summary>How many characters can have a letter: ! to ~.</summary>
  public const int CharacterCount = 94;

  /// <summary>What stands in <see cref="Offsets"/> for a character without a letter.</summary>
  public const ushort NoLetter = 0xFFFF;

  internal const int NameSize = 12;
  internal const int UnusedSize = 4;

  /// <summary>The most columns and rows of a letter that is drawn. TheDraw itself makes at most 30 by 12, without what is below the base line.</summary>
  internal const int MaxDrawnColumns = 80;
  internal const int MaxDrawnRows = 50;

  internal const byte EndOfLetter = 0x00;
  internal const byte NextRow = 0x0D;
  internal const byte BelowBaseLine = (byte)'&';

  /// <summary>Light grey on black, for fonts that have no colour.</summary>
  internal const byte NoColor = 0x07;

  internal const byte Blank = 0x20;

  /// <summary>The characters for the parts A to O of an outline.</summary>
  private static ReadOnlySpan<byte> _Outline => [0xCD, 0xC4, 0xB3, 0xBA, 0xD5, 0xBB, 0xD6, 0xBF, 0xC8, 0xBE, 0xC0, 0xBD, 0xB5, 0xC7, Blank];

  /// <summary>The name, at most 12 characters.</summary>
  public string Name => Cp437.GetString(this.NameField.AsSpan(0, this.NameLength));

  /// <summary>How much of <see cref="NameField"/> is the name.</summary>
  public byte NameLength { get; init; }

  /// <summary>The 12 bytes kept for the name.</summary>
  public byte[] NameField { get; init; } = new byte[NameSize];

  /// <summary>The 4 bytes behind the name, whose use is not known.</summary>
  public byte[] Unused { get; init; } = new byte[UnusedSize];

  /// <summary>What the letters are made of.</summary>
  public TheDrawFontType Type { get; init; }

  /// <summary>Columns between two letters.</summary>
  public byte Spacing { get; init; }

  /// <summary>Where in <see cref="Letters"/> the letter of each character starts, from ! on.</summary>
  public ushort[] Offsets { get; init; } = [];

  /// <summary>The letters.</summary>
  public byte[] Letters { get; init; } = [];

  /// <summary>Whether a character has a letter.</summary>
  public bool Has(char character)
    => character - FirstCharacter is >= 0 and var index && index < this.Offsets.Length && this.Offsets[index] != NoLetter;

  /// <summary>The columns and rows of the letter of a character, those the file states or those its rows take, whichever is more.</summary>
  internal (int Columns, int Rows) Measure(int index) {
    var (columns, rows) = (0, 0);
    if (this.Offsets[index] is not NoLetter and var start)
      (columns, rows) = (this.Letters[start], this.Letters[start + 1]);
    foreach (var cell in this.CellsOf(index))
      (columns, rows) = (Math.Max(columns, cell.Column + 1), Math.Max(rows, cell.Row + 1));

    return columns <= MaxDrawnColumns && rows <= MaxDrawnRows
      ? (columns, rows)
      : throw new InvalidDataException($"{TheDrawFontFile.FormatName}: the letter for '{(char)(FirstCharacter + index)}' has {columns} columns and {rows} rows; at most {MaxDrawnColumns} and {MaxDrawnRows} are drawn.");
  }

  /// <summary>What the letter of a character puts on the screen.</summary>
  internal IEnumerable<(int Column, int Row, byte Character, byte Attribute)> CellsOf(int index) {
    if (this.Offsets[index] == NoLetter)
      yield break;

    var letters = this.Letters;
    var (column, row) = (0, 0);
    for (var at = this.Offsets[index] + 2; at < letters.Length && letters[at] != EndOfLetter; ++at) {
      var character = letters[at];
      if (character == NextRow) {
        (column, row) = (0, row + 1);
        continue;
      }

      if (character == BelowBaseLine && (at + 1 == letters.Length || letters[at + 1] is NextRow or EndOfLetter))
        continue;

      var attribute = NoColor;
      switch (this.Type) {
        case TheDrawFontType.Color when ++at == letters.Length:
          throw new InvalidDataException($"{TheDrawFontFile.FormatName}: the letter for '{(char)(FirstCharacter + index)}' ends with a character that has no colour.");
        case TheDrawFontType.Color:
          attribute = letters[at];
          break;
        case TheDrawFontType.Outline:
          character = character switch {
            >= (byte)'A' and <= (byte)'O' => _Outline[character - 'A'],
            (byte)'@' => Blank,
            _ => character,
          };
          break;
      }

      yield return (column++, row, character, attribute);
    }
  }
}
