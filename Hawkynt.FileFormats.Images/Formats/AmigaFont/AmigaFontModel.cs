using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.PcScreenFont;

namespace FileFormat.AmigaFont;

/// <summary>How a font is drawn, as the system could do with a plain one.</summary>
[Flags]
public enum AmigaFontStyles : byte {

  /// <summary>A plain font.</summary>
  None = 0,

  /// <summary>A line runs under the baseline.</summary>
  Underlined = 0x01,

  /// <summary>Bold.</summary>
  Bold = 0x02,

  /// <summary>Slanted.</summary>
  Italic = 0x04,

  /// <summary>Wider than normal.</summary>
  Extended = 0x08,

  /// <summary>The font has planes and colours.</summary>
  Color = 0x40,

  /// <summary>The entry in the contents file has tags.</summary>
  Tagged = 0x80,
}

/// <summary>Where a font is from and what it is for.</summary>
[Flags]
public enum AmigaFontTraits : byte {

  /// <summary>Nothing is said.</summary>
  None = 0,

  /// <summary>The font is in the ROM.</summary>
  FromRom = 0x01,

  /// <summary>The font is from a disk.</summary>
  FromDisk = 0x02,

  /// <summary>Text runs from right to left.</summary>
  RightToLeft = 0x04,

  /// <summary>Made for a screen with tall pixels, 640x200.</summary>
  TallPixels = 0x08,

  /// <summary>Made for a screen with wide pixels, 320x400.</summary>
  WidePixels = 0x10,

  /// <summary>The characters differ in width.</summary>
  Proportional = 0x20,

  /// <summary>The size was drawn, not scaled from another.</summary>
  Designed = 0x40,

  /// <summary>The font has been removed from the list of the system.</summary>
  Removed = 0x80,
}

/// <summary>What the colours of a font are.</summary>
[Flags]
public enum AmigaFontColorKinds : ushort {

  /// <summary>Nothing is said.</summary>
  None = 0,

  /// <summary>The colours of the designer.</summary>
  OwnColors = 0x0001,

  /// <summary>Even steps of brightness from the lowest to the highest colour.</summary>
  Greys = 0x0002,

  /// <summary>Smoothed edges: from the background to the full colour of the character.</summary>
  Smoothed = 0x0004,
}

/// <summary>Where a glyph lies in the bitmap that all glyphs of a size share.</summary>
/// <param name="Column">The column of its leftmost pixels.</param>
/// <param name="Width">How many columns it takes.</param>
public readonly record struct AmigaFontPlace(ushort Column, ushort Width);

/// <summary>Something more that a contents file says about a size.</summary>
/// <param name="Number">What it is about.</param>
/// <param name="Value">What it says.</param>
public readonly record struct AmigaFontTag(uint Number, uint Value) {

  /// <summary>The tag for the dots per inch, across in the high half of the value and down in the low half.</summary>
  public const uint DeviceDpi = 0x80000001;
}

/// <summary>What a colour font has beyond a plain one.</summary>
public sealed record AmigaFontColors {

  /// <summary>What the colours are.</summary>
  public AmigaFontColorKinds Kinds { get; init; } = AmigaFontColorKinds.OwnColors;

  /// <summary>The colour that the pen of the text replaces, or 255 for none.</summary>
  public byte ForegroundColor { get; init; } = byte.MaxValue;

  /// <summary>The lowest colour in the font.</summary>
  public byte LowestColor { get; init; }

  /// <summary>The highest colour in the font.</summary>
  public byte HighestColor { get; init; }

  /// <summary>Which planes of the screen the planes of the font go to, one bit each.</summary>
  public byte PlanePick { get; init; } = byte.MaxValue;

  /// <summary>What the other planes of the screen are filled with, one bit each.</summary>
  public byte PlaneOnOff { get; init; }

  /// <summary>The colours with 4 bits each for red, green and blue.</summary>
  public IReadOnlyList<ushort> ColorTable { get; init; } = [];
}

/// <summary>A font in one size.</summary>
public sealed record AmigaFontSize {

  /// <summary>The path of the file from the folder of the contents file, such as <c>topaz/11</c>; empty if the file was read alone.</summary>
  public string FileName { get; init; } = "";

  /// <summary>What the contents file says beyond the path and the size.</summary>
  public IReadOnlyList<AmigaFontTag> Tags { get; init; } = [];

  /// <summary>The name in the file, up to 32 characters.</summary>
  public string Name { get; init; } = "";

  /// <summary>The revision of the font.</summary>
  public ushort Revision { get; init; }

  /// <summary>How many rows each character has.</summary>
  public ushort Height { get; init; }

  /// <summary>How the font is drawn.</summary>
  public AmigaFontStyles Styles { get; init; }

  /// <summary>Where the font is from and what it is for.</summary>
  public AmigaFontTraits Traits { get; init; }

  /// <summary>How far the pen moves for a character without spacing of its own.</summary>
  public ushort NominalWidth { get; init; }

  /// <summary>The row of the baseline, counted from the top.</summary>
  public ushort Baseline { get; init; }

  /// <summary>By how many pixels the characters are smeared to make them bold.</summary>
  public ushort BoldSmear { get; init; }

  /// <summary>The code of the first character.</summary>
  public byte FirstCharacter { get; init; }

  /// <summary>The code of the last character.</summary>
  public byte LastCharacter { get; init; }

  /// <summary>How many bytes a row of the bitmap has; even.</summary>
  public ushort BytesPerRow { get; init; }

  /// <summary>The bitmap with all glyphs side by side, or in a colour font one for each bit of the colour, lowest first.</summary>
  public IReadOnlyList<byte[]> Planes { get; init; } = [];

  /// <summary>Where the glyphs lie: one for each character, and normally one more for all missing characters.</summary>
  public IReadOnlyList<AmigaFontPlace> Places { get; init; } = [];

  /// <summary>How far the pen moves for each place, or <c>null</c> where it is the nominal width.</summary>
  public IReadOnlyList<short>? Spacing { get; init; }

  /// <summary>How many pixels stay free in front of each glyph, or <c>null</c> where none do.</summary>
  public IReadOnlyList<short>? Kerning { get; init; }

  /// <summary>What a colour font has beyond a plain one, or <c>null</c>.</summary>
  public AmigaFontColors? Colors { get; init; }

  /// <summary>How many characters the font has without the glyph for missing ones.</summary>
  public int CharacterCount => this.LastCharacter - this.FirstCharacter + 1;

  /// <summary>How many glyphs the sheet shows: that for missing characters counts only if it has any width.</summary>
  internal int DrawnCount => this.Places.Count > this.CharacterCount && this.Places[this.CharacterCount].Width > 0 ? this.CharacterCount + 1 : this.CharacterCount;

  internal BdfFontBox BoxOf(int index) => new(this.Places[index].Width, this.Height, this.Kerning?[index] ?? 0, 0);

  /// <summary>The box of one cell of the sheet: the smallest all glyphs fit in.</summary>
  internal BdfFontBox Cell => Enumerable.Range(0, this.DrawnCount).Select(this.BoxOf).Aggregate(default(BdfFontBox), BdfFontFile.Union);

  internal (int Width, int Height) SheetSize {
    get {
      var cell = this.Cell;
      return PcScreenFontHeader.Sheet(cell.Width, cell.Height, this.DrawnCount);
    }
  }
}
