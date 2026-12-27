using FileFormat.Core;

namespace FileFormat.BdfFont;

/// <summary>A rectangle of pixels, placed by the distance of its lower left corner from the glyph's origin.</summary>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows down.</param>
/// <param name="X">How far right of the origin the left edge is; negative where a glyph reaches back.</param>
/// <param name="Y">How far above the baseline the lower edge is; negative where a glyph descends.</param>
public readonly record struct BdfFontBox(int Width, int Height, int X, int Y) {

  /// <summary>Whether there is not a single pixel in it.</summary>
  public bool IsEmpty => this.Width == 0 || this.Height == 0;

  /// <summary>How many bytes a row takes, each starting on a fresh byte.</summary>
  internal int Stride(int bitsPerPixel) => checked((int)(((long)this.Width * bitsPerPixel + 7) / 8));
}

/// <summary>A pair of numbers: a distance across and one up.</summary>
public readonly record struct BdfFontVector(double X, double Y);

/// <summary>Where the pen goes after a glyph, for a whole font or for one glyph.</summary>
/// <param name="ScalableWidth"><c>SWIDTH</c>: the advance in thousandths of the point size.</param>
/// <param name="DeviceWidth"><c>DWIDTH</c>: the advance in pixels.</param>
/// <param name="VerticalScalableWidth"><c>SWIDTH1</c>: the same as <c>SWIDTH</c> for text running down the page.</param>
/// <param name="VerticalDeviceWidth"><c>DWIDTH1</c>: the same as <c>DWIDTH</c> for text running down the page.</param>
/// <param name="VerticalOrigin"><c>VVECTOR</c>: from the origin of horizontal text to that of vertical text.</param>
public readonly record struct BdfFontMetrics(
  BdfFontVector? ScalableWidth = null,
  BdfFontVector? DeviceWidth = null,
  BdfFontVector? VerticalScalableWidth = null,
  BdfFontVector? VerticalDeviceWidth = null,
  BdfFontVector? VerticalOrigin = null);

/// <summary>One line of the property list.</summary>
/// <param name="Name">What the property is called.</param>
/// <param name="Value">Its value, without the quotation marks around it.</param>
/// <param name="IsQuoted">Whether the value is a string, which is written in quotation marks, rather than a number.</param>
public readonly record struct BdfFontProperty(string Name, string Value, bool IsQuoted);

/// <summary>One glyph.</summary>
public sealed record BdfFontGlyph {

  /// <summary>What the glyph is called.</summary>
  public string Name { get; init; } = "";

  /// <summary>Which character the glyph stands for, or -1 where the font's encoding has none for it.</summary>
  public int Encoding { get; init; } = -1;

  /// <summary>The second number of <c>ENCODING</c>, an index for a glyph without a character.</summary>
  public int? AlternateEncoding { get; init; }

  /// <summary>How far the glyph moves the pen, where it says so itself.</summary>
  public BdfFontMetrics Metrics { get; init; }

  /// <summary>How large the bitmap is and where it lies.</summary>
  public BdfFontBox Box { get; init; }

  /// <summary>The attributes X11 attaches to a glyph, or <c>null</c>.</summary>
  public ushort? Attributes { get; init; }

  /// <summary>The bitmap, top row first, each row starting on a fresh byte, leftmost pixel in the top bits.</summary>
  public byte[] Bitmap { get; init; } = [];
}
