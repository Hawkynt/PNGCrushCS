using System;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.UnifontHex;

/// <summary>Writes GNU Unifont HEX files.</summary>
public static class UnifontHexWriter {

  public static byte[] ToBytes(UnifontHexFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Glyphs.Count == 0)
      throw new ArgumentException("A font needs a glyph.", nameof(file));

    var text = new StringBuilder();
    var height = file.Glyphs[0].Height;
    foreach (var glyph in file.Glyphs) {
      _Check(glyph, height);
      _Append(text, glyph.Notes);
      text.Append(glyph.CodePoint.ToString(glyph.CodePoint > 0xFFFF ? "X6" : $"X{glyph.CodeDigits}")).Append(':').Append(Convert.ToHexString(glyph.Bitmap)).Append('\n');
    }

    _Append(text, file.Notes);
    return Encoding.UTF8.GetBytes(text.ToString());
  }

  private static void _Append(StringBuilder text, IReadOnlyList<string> notes) {
    foreach (var note in notes) {
      if (note.AsSpan().ContainsAny('\r', '\n') || (note.Length > 0 && note[0] != '#'))
        throw new ArgumentException($"A note is one line that is empty or starts with #, not \"{note}\".");

      text.Append(note).Append('\n');
    }
  }

  private static void _Check(UnifontHexGlyph glyph, int height) {
    if (glyph.CodePoint is < 0 or > UnicodeNumbering.Last)
      throw new ArgumentException($"Unicode has no code point {glyph.CodePoint}.");
    if (glyph.CodeDigits is < 4 or > 6)
      throw new ArgumentException($"A code point has 4 to 6 digits, not {glyph.CodeDigits}.");
    if (glyph.Height != height)
      throw new ArgumentException($"The glyph of {glyph.CodePoint:X4} has {glyph.Height} rows, the first one {height}.");

    var isKnown = height == UnifontHexFile.UnifontHeight ? glyph.Width is 8 or 16 or 24 or 32 : glyph.Width == 8 && height is >= 8 and < 32;
    if (!isKnown || glyph.Bitmap.Length != glyph.Width / 8 * height)
      throw new ArgumentException($"The glyph of {glyph.CodePoint:X4} with {glyph.Width}x{height} pixels in {glyph.Bitmap.Length} bytes has no form in this format.");
  }
}
