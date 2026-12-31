using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace FileFormat.FigletFont;

/// <summary>unscii-16 by Viznut (public domain): characters of 8×16 dots whose lines and blocks join, two cells wide for some.</summary>
internal static class UnsciiFont {

  public const int CellWidth = 8;
  public const int CellHeight = 16;

  /// <summary>An empty box for what the font does not have.</summary>
  private static readonly Rune _Missing = new(0x25AF);

  private static readonly Lazy<Dictionary<Rune, byte[]>> _glyphs = new(_Load);

  /// <summary>Every character with the dots of its one cell.</summary>
  public static IEnumerable<(Rune Character, byte[] Dots)> OneCellWide => _glyphs.Value.Where(static g => g.Value.Length == CellHeight).Select(static g => (g.Key, g.Value));

  /// <summary>The dots of a character row by row, a byte for each cell it takes.</summary>
  public static byte[] DotsOf(Rune character) {
    var glyphs = _glyphs.Value;
    if (glyphs.TryGetValue(character, out var dots))
      return dots;

    // A circled or Gothic letter is drawn as the plain one.
    var plain = character == Rune.ReplacementChar ? "" : character.ToString().Normalize(NormalizationForm.FormKC);
    return Rune.TryGetRuneAt(plain.Length == 0 ? " " : plain, 0, out var first) && first.Utf16SequenceLength == plain.Length && glyphs.TryGetValue(first, out dots)
      ? dots
      : glyphs[_Missing];
  }

  /// <summary>The cells a character takes: two for those of East Asia, by the ranges of libcaca.</summary>
  public static int ColumnsOf(Rune character) => character.Value switch {
    >= 0x2E80 and < 0xA700 or >= 0xAC00 and < 0xD800 or >= 0xF900 and < 0xFB00 or >= 0xFE20 and < 0xFE70
      or >= 0xFF00 and < 0xFF61 or >= 0xFFE0 and < 0xFFE8 or >= 0x20000 and < 0xE0000 => 2,
    _ => 1,
  };

  /// <summary>Each glyph is its character in three bytes, the cells it takes, and its rows.</summary>
  private static Dictionary<Rune, byte[]> _Load() {
    using var stream = typeof(UnsciiFont).Assembly.GetManifestResourceStream("FileFormat.FigletFont.Unscii16.dfl")
      ?? throw new InvalidOperationException("The font unscii-16 is not in the assembly.");
    using var unpacked = new MemoryStream();
    using (var deflate = new DeflateStream(stream, CompressionMode.Decompress))
      deflate.CopyTo(unpacked);

    Dictionary<Rune, byte[]> result = [];
    for (var rest = unpacked.GetBuffer().AsSpan(0, (int)unpacked.Length); !rest.IsEmpty;) {
      var length = rest[3] * CellHeight;
      result[new(rest[0] | rest[1] << 8 | rest[2] << 16)] = rest.Slice(4, length).ToArray();
      rest = rest[(4 + length)..];
    }

    return result;
  }
}
