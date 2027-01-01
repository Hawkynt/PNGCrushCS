using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.UnifontHex;

/// <summary>Reads GNU Unifont HEX files.</summary>
public static class UnifontHexReader {

  /// <summary>Digits of an 8x16 glyph. Fewer are fewer rows, and up to twice as many are more rows of a glyph 8 pixels wide.</summary>
  private const int _NarrowDigits = 32;

  /// <summary>Digits of the lowest glyph, 8x8.</summary>
  internal const int FewestDigits = 16;

  public static UnifontHexFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Unifont HEX file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static UnifontHexFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static UnifontHexFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static UnifontHexFile FromSpan(ReadOnlySpan<byte> data) {
    var glyphs = new List<UnifontHexGlyph>();
    var notes = new List<string>();
    for (var number = 1; !data.IsEmpty; ++number) {
      var line = _NextLine(ref data, out _);
      if (_IsNote(line)) {
        notes.Add(Encoding.UTF8.GetString(line));
        continue;
      }

      if (!_TryParse(line, out var glyph))
        throw new InvalidDataException($"Line {number} is no glyph of a Unifont HEX file.");
      if (glyphs.Count > 0 && glyph.Height != glyphs[0].Height)
        throw new InvalidDataException($"The glyph in line {number} has {glyph.Height} rows, the first one {glyphs[0].Height}.");

      glyphs.Add(notes.Count == 0 ? glyph : glyph with { Notes = notes.ToArray() });
      notes.Clear();
    }

    return glyphs.Count > 0
      ? new() { Glyphs = glyphs, Notes = notes }
      : throw new InvalidDataException("The Unifont HEX file has no glyph.");
  }

  /// <summary>Whether the first line that is no comment is a glyph, or <c>null</c> where the bytes end before that is clear.</summary>
  internal static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    while (!header.IsEmpty) {
      var line = _NextLine(ref header, out var isWhole);
      if (_IsNote(line))
        continue;
      if (_TryParse(line, out _))
        return true;
      if (isWhole)
        return false;

      // The line is cut off. Enough digits say as much as all of them.
      var colon = line.IndexOf((byte)':');
      if (colon < 0)
        return line.Length <= 6 && _AreDigits(line) ? null : false;

      var digits = line[(colon + 1)..];
      return !_TryParseCode(line[..colon], out _) || !_AreDigits(digits) ? false : digits.Length >= FewestDigits ? true : null;
    }

    return null;
  }

  private static ReadOnlySpan<byte> _NextLine(ref ReadOnlySpan<byte> data, out bool isWhole) {
    var end = data.IndexOf((byte)'\n');
    isWhole = end >= 0;
    var line = isWhole ? data[..end] : data;
    data = isWhole ? data[(end + 1)..] : [];
    return line.TrimEnd(" \t\r"u8);
  }

  private static bool _IsNote(ReadOnlySpan<byte> line) => line.IsEmpty || line[0] == '#';

  private static bool _AreDigits(ReadOnlySpan<byte> text) {
    foreach (var symbol in text)
      if (!char.IsAsciiHexDigit((char)symbol))
        return false;

    return true;
  }

  private static bool _TryParseCode(ReadOnlySpan<byte> text, out int codePoint) {
    codePoint = 0;
    if (text.Length is < 4 or > 6 || !_AreDigits(text))
      return false;

    foreach (var symbol in text)
      codePoint = codePoint << 4 | _Value(symbol);

    return codePoint <= UnicodeNumbering.Last;
  }

  private static bool _TryParse(ReadOnlySpan<byte> line, out UnifontHexGlyph glyph) {
    glyph = null!;
    var colon = line.IndexOf((byte)':');
    if (colon < 0 || !_TryParseCode(line[..colon], out var codePoint))
      return false;

    var digits = line[(colon + 1)..];
    var width = digits.Length switch {
      64 or 96 or 128 => digits.Length / _NarrowDigits * 8,
      >= FewestDigits and < 64 when digits.Length % 2 == 0 => 8,
      _ => 0,
    };
    if (width == 0 || !_AreDigits(digits))
      return false;

    var bitmap = new byte[digits.Length / 2];
    for (var i = 0; i < bitmap.Length; ++i)
      bitmap[i] = (byte)(_Value(digits[2 * i]) << 4 | _Value(digits[2 * i + 1]));

    glyph = new() { CodePoint = codePoint, CodeDigits = colon, Width = width, Bitmap = bitmap };
    return true;
  }

  private static int _Value(byte digit) => digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10;
}
