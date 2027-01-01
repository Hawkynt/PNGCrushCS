using System;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.MagickText;

/// <summary>The names ImageMagick gives to colours of SVG and X11.</summary>
internal static class MagickTextNames {

  /// <summary>Of several names for a colour, the first that ImageMagick finds.</summary>
  private const string _NAMES = """
    black:000000 red:FF0000 magenta:FF00FF green:008000 cyan:00FFFF blue:0000FF yellow:FFFF00 white:FFFFFF AliceBlue:F0F8FF
    AntiqueWhite:FAEBD7 aquamarine:7FFFD4 azure:F0FFFF beige:F5F5DC bisque:FFE4C4 BlanchedAlmond:FFEBCD BlueViolet:8A2BE2 brown:A52A2A
    burlywood:DEB887 CadetBlue:5F9EA0 chartreuse:7FFF00 chocolate:D2691E coral:FF7F50 CornflowerBlue:6495ED cornsilk:FFF8DC crimson:DC143C
    DarkBlue:00008B DarkCyan:008B8B DarkGoldenrod:B8860B DarkGray:A9A9A9 DarkGreen:006400 DarkKhaki:BDB76B DarkMagenta:8B008B
    DarkOliveGreen:556B2F DarkOrange:FF8C00 DarkOrchid:9932CC DarkRed:8B0000 DarkSalmon:E9967A DarkSeaGreen:8FBC8F DarkSlateBlue:483D8B
    DarkSlateGray:2F4F4F DarkTurquoise:00CED1 DarkViolet:9400D3 DeepPink:FF1493 DeepSkyBlue:00BFFF DimGray:696969 DodgerBlue:1E90FF
    firebrick:B22222 FloralWhite:FFFAF0 ForestGreen:228B22 fractal:808080 gainsboro:DCDCDC GhostWhite:F8F8FF gold:FFD700 goldenrod:DAA520
    gray:7E7E7E GreenYellow:ADFF2F grey:BEBEBE grey1:030303 grey10:1A1A1A grey11:1C1C1C grey12:1F1F1F grey13:212121 grey14:242424
    grey15:262626 grey16:292929 grey17:2B2B2B grey18:2E2E2E grey19:303030 grey2:050505 grey20:333333 grey21:363636 grey22:383838
    grey23:3B3B3B grey24:3D3D3D grey25:404040 grey26:424242 grey27:454545 grey28:474747 grey29:4A4A4A grey3:080808 grey30:4D4D4D
    grey31:4F4F4F grey32:525252 grey33:545454 grey34:575757 grey35:595959 grey36:5C5C5C grey37:5E5E5E grey38:616161 grey39:636363
    grey4:0A0A0A grey40:666666 grey42:6B6B6B grey43:6E6E6E grey44:707070 grey45:737373 grey46:757575 grey47:787878 grey48:7A7A7A
    grey49:7D7D7D grey5:0D0D0D grey50:7F7F7F grey51:828282 grey52:858585 grey53:878787 grey54:8A8A8A grey55:8C8C8C grey56:8F8F8F
    grey57:919191 grey58:949494 grey59:969696 grey6:0F0F0F grey60:999999 grey61:9C9C9C grey62:9E9E9E grey63:A1A1A1 grey64:A3A3A3
    grey65:A6A6A6 grey66:A8A8A8 grey67:ABABAB grey68:ADADAD grey69:B0B0B0 grey7:121212 grey70:B3B3B3 grey71:B5B5B5 grey72:B8B8B8
    grey73:BABABA grey74:BDBDBD grey75:BFBFBF grey76:C2C2C2 grey77:C4C4C4 grey78:C7C7C7 grey79:C9C9C9 grey8:141414 grey80:CCCCCC
    grey81:CFCFCF grey82:D1D1D1 grey83:D4D4D4 grey84:D6D6D6 grey85:D9D9D9 grey86:DBDBDB grey87:DEDEDE grey88:E0E0E0 grey89:E3E3E3
    grey9:171717 grey90:E5E5E5 grey91:E8E8E8 grey92:EBEBEB grey93:EDEDED grey94:F0F0F0 grey95:F2F2F2 grey96:F5F5F5 grey97:F7F7F7
    grey98:FAFAFA grey99:FCFCFC honeydew:F0FFF0 HotPink:FF69B4 IndianRed:CD5C5C indigo:4B0082 ivory:FFFFF0 khaki:F0E68C lavender:E6E6FA
    LavenderBlush:FFF0F5 LawnGreen:7CFC00 LemonChiffon:FFFACD LightBlue:ADD8E6 LightCoral:F08080 LightCyan:E0FFFF
    LightGoldenrodYellow:FAFAD2 LightGray:D3D3D3 LightGreen:90EE90 LightPink:FFB6C1 LightSalmon:FFA07A LightSeaGreen:20B2AA
    LightSkyBlue:87CEFA LightSlateGray:778899 LightSteelBlue:B0C4DE LightYellow:FFFFE0 lime:00FF00 LimeGreen:32CD32 linen:FAF0E6
    maroon:800000 MediumAquamarine:66CDAA MediumBlue:0000CD MediumOrchid:BA55D3 MediumPurple:9370DB MediumSeaGreen:3CB371
    MediumSlateBlue:7B68EE MediumSpringGreen:00FA9A MediumTurquoise:48D1CC MediumVioletRed:C71585 MidnightBlue:191970 MintCream:F5FFFA
    MistyRose:FFE4E1 moccasin:FFE4B5 NavajoWhite:FFDEAD navy:000080 OldLace:FDF5E6 olive:808000 OliveDrab:6B8E23 orange:FFA500
    OrangeRed:FF4500 orchid:DA70D6 PaleGoldenrod:EEE8AA PaleGreen:98FB98 PaleTurquoise:AFEEEE PaleVioletRed:DB7093 PapayaWhip:FFEFD5
    PeachPuff:FFDAB9 peru:CD853F pink:FFC0CB plum:DDA0DD PowderBlue:B0E0E6 purple:800080 RosyBrown:BC8F8F RoyalBlue:4169E1
    SaddleBrown:8B4513 salmon:FA8072 SandyBrown:F4A460 SeaGreen:2E8B57 seashell:FFF5EE sienna:A0522D silver:C0C0C0 SkyBlue:87CEEB
    SlateBlue:6A5ACD SlateGray:708090 snow:FFFAFA SpringGreen:00FF7F SteelBlue:4682B4 tan:D2B48C teal:008080 thistle:D8BFD8 tomato:FF6347
    turquoise:40E0D0 violet:EE82EE wheat:F5DEB3 YellowGreen:9ACD32
    """;

  private static readonly Dictionary<uint, string> _ByColor = _Parse();

  /// <summary>The name of an opaque colour of 8 bits a sample, or <c>null</c>.</summary>
  public static string? Find(uint rgb) => _ByColor.GetValueOrDefault(rgb);

  private static Dictionary<uint, string> _Parse() {
    var result = new Dictionary<uint, string>();
    foreach (var entry in _NAMES.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
      var colon = entry.IndexOf(':');
      result.Add(uint.Parse(entry.AsSpan(colon + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture), entry[..colon]);
    }

    return result;
  }
}
