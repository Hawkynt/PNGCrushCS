namespace FileFormat.YanagisawaPic;

/// <summary>The computer a PIC was made for. It decides over colours, palette and the shape of a pixel.</summary>
public enum YanagisawaPicModel {

  /// <summary>Sharp X68000; also what MSX programs write, which say so in the comment only.</summary>
  X68000 = 0,

  /// <summary>NEC PC-88VA.</summary>
  Pc88Va = 1,

  /// <summary>Fujitsu FM Towns.</summary>
  FmTowns = 2,

  /// <summary>Apple Macintosh.</summary>
  Macintosh = 3,

  /// <summary>No computer in particular; the header states position and shape of the pixels.</summary>
  Generic = 15,
}
