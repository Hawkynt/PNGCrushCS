using System.Collections.Generic;

namespace FileFormat.WindowsFont;

/// <summary>What the fonts of a file are kept in.</summary>
public enum WindowsFontContainer {

  /// <summary>Nothing: the file is a single font (.fnt).</summary>
  None,

  /// <summary>The resources of a 16-bit Windows library, which is what a .fon file normally is.</summary>
  NewExecutable,

  /// <summary>The resources of a 32-bit or 64-bit Windows library.</summary>
  PortableExecutable,
}

/// <summary>One movement of the pen that draws a vector glyph.</summary>
/// <param name="IsPenUp">Whether the pen only moves and draws nothing.</param>
/// <param name="X">How far it goes to the right.</param>
/// <param name="Y">How far it goes down.</param>
public readonly record struct WindowsFontStroke(bool IsPenUp, sbyte X, sbyte Y);

/// <summary>One character of a font.</summary>
public sealed record WindowsFontGlyph {

  /// <summary>How wide the character is, in pixels.</summary>
  public ushort Width { get; init; }

  /// <summary>The bitmap of a raster font, top row first, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  /// <remarks>This is so in every version, however the file orders its bytes.</remarks>
  public byte[] Bitmap { get; init; } = [];

  /// <summary>The strokes of a vector font. The pen starts in the upper left corner of the character.</summary>
  public IReadOnlyList<WindowsFontStroke> Strokes { get; init; } = [];
}

/// <summary>One font: a typeface in one size.</summary>
public sealed record WindowsFontStrike {

  /// <summary>Which version of Windows the layout is from: 0x100, 0x200 or 0x300.</summary>
  public ushort Version { get; init; } = 0x200;

  /// <summary>The copyright notice, at most 60 characters.</summary>
  public string Copyright { get; init; } = "";

  /// <summary>Whether the characters are strokes rather than bitmaps.</summary>
  public bool IsVector { get; init; }

  /// <summary>The type word but for the bit <see cref="IsVector"/> stands for, normally zero.</summary>
  public ushort TypeFlags { get; init; }

  /// <summary>The point size the font looks best at.</summary>
  public ushort Points { get; init; }

  /// <summary>Dots to the inch down, on the device the font was drawn for.</summary>
  public ushort VerticalResolution { get; init; }

  /// <summary>Dots to the inch across.</summary>
  public ushort HorizontalResolution { get; init; }

  /// <summary>How far the baseline is below the top of a character.</summary>
  public ushort Ascent { get; init; }

  /// <summary>How much of the height is meant for accents.</summary>
  public ushort InternalLeading { get; init; }

  /// <summary>How much space belongs between two lines.</summary>
  public ushort ExternalLeading { get; init; }

  /// <summary>Whether the font is italic.</summary>
  public bool IsItalic { get; init; }

  /// <summary>Whether the font is underlined.</summary>
  public bool IsUnderlined { get; init; }

  /// <summary>Whether the font is struck out.</summary>
  public bool IsStruckOut { get; init; }

  /// <summary>How bold the font is, from 1 to 1000; 400 is regular.</summary>
  public ushort Weight { get; init; } = 400;

  /// <summary>The Windows character set, such as 0 for ANSI, 2 for symbols and 255 for that of the machine.</summary>
  public byte CharacterSet { get; init; }

  /// <summary>The width of every character, or zero where each has its own.</summary>
  /// <remarks>Versions 2 and 3 keep a width for every raster character all the same, and some fonts have it differ.</remarks>
  public ushort PixelWidth { get; init; }

  /// <summary>How tall every character is.</summary>
  public ushort PixelHeight { get; init; }

  /// <summary>The family in the high four bits, and in the lowest whether widths vary.</summary>
  public byte PitchAndFamily { get; init; }

  /// <summary>The width of an X.</summary>
  public ushort AverageWidth { get; init; }

  /// <summary>The width of the widest character, as the font states it.</summary>
  public ushort MaximumWidth { get; init; }

  /// <summary>The character the first glyph stands for; the others follow in order.</summary>
  public byte FirstCharacter { get; init; }

  /// <summary>The glyph shown for characters the font does not have, counted from the first.</summary>
  public byte DefaultCharacter { get; init; }

  /// <summary>The glyph lines are broken at, counted from the first.</summary>
  public byte BreakCharacter { get; init; }

  /// <summary>What device the font is for; normally empty.</summary>
  public string DeviceName { get; init; } = "";

  /// <summary>The name of the typeface.</summary>
  public string FaceName { get; init; } = "";

  /// <summary>What version 3 says of the kind of its glyphs: 1 for fixed and 2 for varying widths, 16 for one colour.</summary>
  public uint Flags { get; init; }

  /// <summary>The space before every character, in version 3.</summary>
  public ushort SpaceBefore { get; init; }

  /// <summary>The width of every character without the space around it, in version 3.</summary>
  public ushort SpaceWithin { get; init; }

  /// <summary>The space after every character, in version 3.</summary>
  public ushort SpaceAfter { get; init; }

  /// <summary>The width of the blank that versions 2 and 3 keep after the last raster character.</summary>
  public ushort AbsoluteSpaceWidth { get; init; }

  /// <summary>The characters in order, at most 256.</summary>
  public IReadOnlyList<WindowsFontGlyph> Glyphs { get; init; } = [];
}
