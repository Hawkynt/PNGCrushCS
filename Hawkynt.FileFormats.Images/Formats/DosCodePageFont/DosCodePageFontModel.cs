using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.DosCodePageFont;

/// <summary>How a file of code pages is laid out.</summary>
public enum DosCodePageFontVariant {

  /// <summary><c>FONT</c> of MS-DOS, PC DOS and Windows 9x, with places from the start of the file.</summary>
  Font,

  /// <summary><c>FONT.NT</c> of Windows NT, with places from the start of each entry.</summary>
  FontNt,

  /// <summary><c>DRFONT</c> of DR DOS, where the code pages share their glyphs.</summary>
  DrFont,

  /// <summary>A single code page without a head, as the Linux console takes it.</summary>
  Single,
}

/// <summary>A code page and what shows it on one device.</summary>
public sealed record DosCodePage {

  /// <summary>The device of most fonts: EGA and everything after it.</summary>
  public const string DefaultDevice = "EGA";

  /// <summary>The number of the code page, such as 437.</summary>
  public ushort Number { get; init; }

  /// <summary>The name of the device, up to 8 characters.</summary>
  public string Device { get; init; } = DefaultDevice;

  /// <summary>The fonts of a screen, normally 16, 14 and 8 rows high.</summary>
  public IReadOnlyList<DosCodePageFontStrike> Strikes { get; init; } = [];

  /// <summary>What a printer is sent, from the kind of its font on, or <c>null</c> for a screen.</summary>
  public byte[]? PrinterData { get; init; }
}

/// <summary>The characters of a code page in one size.</summary>
public sealed record DosCodePageFontStrike {

  /// <summary>How wide each character is; 8 in all known files.</summary>
  public byte Width { get; init; }

  /// <summary>How many rows each character has.</summary>
  public byte Height { get; init; }

  /// <summary>The vertical aspect ratio; 0 in all known files.</summary>
  public byte VerticalAspect { get; init; }

  /// <summary>The horizontal aspect ratio; 0 in all known files.</summary>
  public byte HorizontalAspect { get; init; }

  /// <summary>How many characters there are; 256 in all known files.</summary>
  public ushort CharacterCount { get; init; }

  /// <summary>The characters one after the other, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  public byte[] Bitmap { get; init; } = [];

  /// <summary>How many bytes one character takes.</summary>
  public int BytesPerCharacter => BilevelRows.Stride(this.Width) * this.Height;

  internal (int Width, int Height) SheetSize => PcScreenFontHeader.Sheet(this.Width, this.Height, this.CharacterCount);
}
