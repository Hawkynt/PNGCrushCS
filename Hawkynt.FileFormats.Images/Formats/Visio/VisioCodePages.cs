using System;
using System.Linq;
using System.Text;

namespace FileFormat.Visio;

/// <summary>Reads characters of the times before Unicode.</summary>
internal static class VisioCodePages {

  /// <summary>Stands for the characters of the typeface Symbol.</summary>
  public const int Symbol = 2;

  private const int _Western = 1252;

  /// <summary>The characters of Symbol from 20h on.</summary>
  /// <remarks>From libvisio, whose table is that of the Unicode consortium.</remarks>
  private const string _SymbolCharacters =
    "\u0020\u0021\u2200\u0023\u2203\u0025\u0026\u220D\u0028\u0029\u2217\u002B\u002C\u2212\u002E\u002F" +
    "\u0030\u0031\u0032\u0033\u0034\u0035\u0036\u0037\u0038\u0039\u003A\u003B\u003C\u003D\u003E\u003F" +
    "\u2245\u0391\u0392\u03A7\u0394\u0395\u03A6\u0393\u0397\u0399\u03D1\u039A\u039B\u039C\u039D\u039F" +
    "\u03A0\u0398\u03A1\u03A3\u03A4\u03A5\u03C2\u03A9\u039E\u03A8\u0396\u005B\u2234\u005D\u22A5\u005F" +
    "\uF8E5\u03B1\u03B2\u03C7\u03B4\u03B5\u03C6\u03B3\u03B7\u03B9\u03D5\u03BA\u03BB\u03BC\u03BD\u03BF" +
    "\u03C0\u03B8\u03C1\u03C3\u03C4\u03C5\u03D6\u03C9\u03BE\u03C8\u03B6\u007B\u007C\u007D\u223C\u0020" +
    "\u0080\u0081\u0082\u0083\u0084\u0085\u0086\u0087\u0088\u0089\u008A\u008B\u008C\u008D\u008E\u008F" +
    "\u0090\u0091\u0092\u0093\u0094\u0095\u0096\u0097\u0098\u0099\u009A\u009B\u009C\u009D\u009E\u009F" +
    "\u20AC\u03D2\u2032\u2264\u2044\u221E\u0192\u2663\u2666\u2665\u2660\u2194\u2190\u2191\u2192\u2193" +
    "\u00B0\u00B1\u2033\u2265\u00D7\u221D\u2202\u2022\u00F7\u2260\u2261\u2248\u2026\u23D0\u23AF\u21B5" +
    "\u2135\u2111\u211C\u2118\u2297\u2295\u2205\u2229\u222A\u2283\u2287\u2284\u2282\u2286\u2208\u2209" +
    "\u2220\u2207\u00AE\u00A9\u2122\u220F\u221A\u22C5\u00AC\u2227\u2228\u21D4\u21D0\u21D1\u21D2\u21D3" +
    "\u25CA\u3008\u00AE\u00A9\u2122\u2211\u239B\u239C\u239D\u23A1\u23A2\u23A3\u23A7\u23A8\u23A9\u23AA" +
    "\uF8FF\u3009\u222B\u2320\u23AE\u2321\u239E\u239F\u23A0\u23A4\u23A5\u23A6\u23AB\u23AC\u23AD\u0020";

  /// <summary>The code page a character set of Windows goes with.</summary>
  public static int OfCharacterSet(int set) => set switch {
    2 => Symbol, 0x80 => 932, 0x81 => 949, 0x86 => 936, 0x88 => 950, 0xA1 => 1253, 0xA2 => 1254, 0xA3 => 1258, 0xB1 => 1255, 0xB2 => 1256, 0xBA => 1257, 0xCC => 1251, 0xDE => 874, 0xEE => 1250, _ => _Western
  };

  /// <summary>Reads characters that stand for one byte each.</summary>
  /// <param name="bytes">The bytes.</param>
  /// <param name="page">The code page; nought for the western one.</param>
  public static string Decode(string bytes, int page) {
    if (page == Symbol)
      return string.Concat(bytes.Select(character => character < ' ' ? character : character - ' ' < _SymbolCharacters.Length ? _SymbolCharacters[character - ' '] : ' '));

    var encoding = CodePagesEncodingProvider.Instance.GetEncoding(page == 0 ? _Western : page) ?? CodePagesEncodingProvider.Instance.GetEncoding(_Western)!;
    return encoding.GetString(Encoding.Latin1.GetBytes(bytes));
  }

  public static string Decode(ReadOnlySpan<byte> bytes, int page) => Decode(Encoding.Latin1.GetString(bytes), page);
}
