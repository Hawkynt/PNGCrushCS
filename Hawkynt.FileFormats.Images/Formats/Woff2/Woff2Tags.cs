namespace FileFormat.Woff2;

/// <summary>The tables a WOFF2 directory names by a number of six bits.</summary>
internal static class Woff2Tags {

  /// <summary>The number that says a tag of four letters follows.</summary>
  public const int Other = 63;

  /// <summary>The tags in the order of their numbers, from section 4.1 of the recommendation.</summary>
  public static readonly string[] Known = [
    "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
    "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
    "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
    "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
  ];
}
