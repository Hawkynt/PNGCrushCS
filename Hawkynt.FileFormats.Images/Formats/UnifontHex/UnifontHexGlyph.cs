using System.Collections.Generic;

namespace FileFormat.UnifontHex;

/// <summary>One glyph: a line of the file.</summary>
public sealed record UnifontHexGlyph {

  /// <summary>Which character the glyph draws.</summary>
  public int CodePoint { get; init; }

  /// <summary>How many digits a code point up to FFFF is written with: 4, or up to 6 where a file fills them all up.</summary>
  public int CodeDigits { get; init; } = 4;

  /// <summary>Pixels across: 8, 16, 24 or 32.</summary>
  public int Width { get; init; }

  /// <summary>The pixels, top row first, leftmost pixel in the top bit.</summary>
  public byte[] Bitmap { get; init; } = [];

  /// <summary>The comments, with their <c>#</c>, and empty lines in front of the glyph.</summary>
  public IReadOnlyList<string> Notes { get; init; } = [];

  /// <summary>Rows down.</summary>
  public int Height => this.Width < 8 ? 0 : this.Bitmap.Length / (this.Width / 8);
}
