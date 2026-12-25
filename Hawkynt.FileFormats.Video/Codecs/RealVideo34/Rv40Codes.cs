using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>RealVideo 4's codes for intra types and macroblock types, built as FFmpeg's <c>rv40_init_tables</c> builds them.</summary>
internal static class Rv40Codes {

  /// <summary><c>PBTYPE_ESCAPE</c>: the macroblock-type symbol that announces a quantiser change.</summary>
  internal const int Escape = 0xFF;

  internal const int Mode2Patterns = 20;
  private const int _MODE1_TABLES = 90;
  private const int _MODE1_SIZE = 9;
  private const int _MODE2_SIZE = 81;

  private static readonly Lazy<Rv34Vlc> _aicTop = new(() => Rv34Vlc.FromPairs(Rv40Tables.AicTopVlcTab));

  private static readonly Lazy<Rv34Vlc?[]> _aicMode1 = new(() => {
    var tables = new Rv34Vlc?[_MODE1_TABLES];
    for (var i = 0; i < _MODE1_TABLES; ++i)
      if (i % 10 != 9) // every tenth table is empty in the source
        tables[i] = Rv34Vlc.FromPairs(Rv40Tables.AicMode1VlcTabs.Slice(i * _MODE1_SIZE * 2, _MODE1_SIZE * 2));
    return tables;
  });

  private static readonly Lazy<Rv34Vlc[]> _aicMode2 = new(() => {
    var tables = new Rv34Vlc[Mode2Patterns];
    var symbols = new int[_MODE2_SIZE];
    for (var i = 0; i < Mode2Patterns; ++i) {
      var source = Rv40Tables.AicMode2VlcSyms.Slice(i * _MODE2_SIZE, _MODE2_SIZE);
      for (var j = 0; j < _MODE2_SIZE; ++j)
        symbols[j] = source[j];
      tables[i] = Rv34Vlc.FromOrderedLengths(symbols, Rv40Tables.AicMode2VlcBits.Slice(i * _MODE2_SIZE, _MODE2_SIZE));
    }
    return tables;
  });

  private static readonly Lazy<Rv34Vlc[]> _pType = new(() => {
    var tables = new Rv34Vlc[7];
    for (var i = 0; i < tables.Length; ++i)
      tables[i] = Rv34Vlc.FromPairs(Rv40Tables.PtypeVlcTabs.Slice(i * 16, 16));
    return tables;
  });

  private static readonly Lazy<Rv34Vlc[]> _bType = new(() => {
    var tables = new Rv34Vlc[6];
    for (var i = 0; i < tables.Length; ++i)
      tables[i] = Rv34Vlc.FromPairs(Rv40Tables.BtypeVlcTabs.Slice(i * 14, 14));
    return tables;
  });

  /// <summary>The four intra types of a macroblock's top row on the first row of a slice, as one symbol.</summary>
  internal static Rv34Vlc AicTop => _aicTop.Value;

  /// <summary>One intra type, by [above + 10 * left].</summary>
  internal static Rv34Vlc?[] AicMode1 => _aicMode1.Value;

  /// <summary>Two intra types at once, as (first &lt;&lt; 4) | second, by neighbour pattern.</summary>
  internal static Rv34Vlc[] AicMode2 => _aicMode2.Value;

  /// <summary>P-macroblock types, by the neighbours' most common type.</summary>
  internal static Rv34Vlc[] PType => _pType.Value;

  /// <summary>B-macroblock types, by the neighbours' most common type.</summary>
  internal static Rv34Vlc[] BType => _bType.Value;
}
