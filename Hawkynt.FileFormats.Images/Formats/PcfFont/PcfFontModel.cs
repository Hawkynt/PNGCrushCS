using FileFormat.BdfFont;

namespace FileFormat.PcfFont;

/// <summary>How a file orders the bytes of its numbers and the pixels of its glyphs.</summary>
/// <remarks>A font is compiled for a display, and is stored the way that display wants its bitmaps.</remarks>
/// <param name="IsBigEndian">Whether the most significant byte of a number comes first.</param>
/// <param name="IsLeftmostHighest">Whether the leftmost of eight pixels is the most significant bit.</param>
/// <param name="RowAlignment">The multiple of bytes a row of a glyph is filled up to: 1, 2, 4 or 8.</param>
/// <param name="ScanUnit">How many bytes of a row belong together: 1, 2, 4 or 8. Where bytes and bits are ordered differently, the bytes of each two or four are swapped.</param>
public readonly record struct PcfFontLayout(bool IsBigEndian, bool IsLeftmostHighest, int RowAlignment, int ScanUnit) {

  /// <summary>What <c>bdftopcf</c> writes unless told otherwise.</summary>
  public static PcfFontLayout Default => new(true, true, 4, 1);

  /// <summary>The layout the low six bits of a table's format word state.</summary>
  internal static PcfFontLayout FromFormat(uint format)
    => new((format & 4) != 0, (format & 8) != 0, 1 << (int)(format & 3), 1 << (int)((format >> 4) & 3));

  /// <summary>How many bytes are swapped with one another; 1 where they are in order.</summary>
  internal int SwapUnit => this.IsBigEndian != this.IsLeftmostHighest && this.ScanUnit is 2 or 4 ? this.ScanUnit : 1;
}

/// <summary>Which glyph a character is drawn with.</summary>
/// <param name="Code">The character, in the encoding the font's properties name; two-byte codes have the row in the high byte.</param>
/// <param name="Glyph">The index of the glyph.</param>
public readonly record struct PcfFontCharacter(ushort Code, int Glyph);

/// <summary>One glyph.</summary>
public sealed record PcfFontGlyph {

  /// <summary>What the glyph is called, or <c>null</c> where the file holds no names.</summary>
  public string? Name { get; init; }

  /// <summary>The advance in thousandths of the point size, or <c>null</c> where the file holds none.</summary>
  public int? ScalableWidth { get; init; }

  /// <summary>How many pixels the glyph moves the pen.</summary>
  public short Advance { get; init; }

  /// <summary>How large the bitmap is and where it lies.</summary>
  public BdfFontBox Box { get; init; }

  /// <summary>The attributes X11 attaches to a glyph, normally none.</summary>
  public ushort Attributes { get; init; }

  /// <summary>The bitmap, top row first, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  /// <remarks>This is so whatever the <see cref="PcfFontLayout"/> of the file.</remarks>
  public byte[] Bitmap { get; init; } = [];
}
