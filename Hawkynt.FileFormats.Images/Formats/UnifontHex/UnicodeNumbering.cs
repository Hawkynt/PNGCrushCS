using System;

namespace FileFormat.UnifontHex;

/// <summary>Code points for glyphs cut from a picture, which does not say what it shows.</summary>
internal static class UnicodeNumbering {

  /// <summary>The last code point of Unicode.</summary>
  public const int Last = 0x10FFFF;

  private const int _FirstSurrogate = 0xD800;
  private const int _Surrogates = 0x800;

  /// <summary>Counts from zero and leaves out the surrogates, which are no characters.</summary>
  public static int CodePointOf(int index) {
    var codePoint = index < _FirstSurrogate ? index : index + _Surrogates;
    return codePoint <= Last
      ? codePoint
      : throw new ArgumentException($"Unicode has {Last + 1 - _Surrogates} characters, and the picture more cells.", nameof(index));
  }
}
