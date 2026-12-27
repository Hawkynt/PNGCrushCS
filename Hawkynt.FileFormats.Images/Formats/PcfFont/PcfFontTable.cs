namespace FileFormat.PcfFont;

/// <summary>The numbers <c>pcf.h</c> gives the tables of a font and the variants of them.</summary>
internal static class PcfFontTable {
  public const uint Properties = 1 << 0;
  public const uint Accelerators = 1 << 1;
  public const uint Metrics = 1 << 2;
  public const uint Bitmaps = 1 << 3;
  public const uint InkMetrics = 1 << 4;
  public const uint Encodings = 1 << 5;
  public const uint ScalableWidths = 1 << 6;
  public const uint GlyphNames = 1 << 7;
  public const uint BdfAccelerators = 1 << 8;

  /// <summary>The part of a format word that names the variant; the rest is the layout.</summary>
  public const uint VariantMask = 0xFFFFFF00;

  public const uint CompressedMetrics = 0x100;
  public const uint AcceleratorsWithInkBounds = 0x100;

  public const int HeaderSize = 8;
  public const int EntrySize = 16;

  /// <summary>In the encoding table, a character the font does not have.</summary>
  public const ushort NoGlyph = 0xFFFF;

  /// <summary>For how many row alignments the bitmap table states its size.</summary>
  public const int Alignments = 4;
}
