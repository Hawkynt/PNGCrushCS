using System;

namespace FileFormat.YanagisawaPic;

/// <summary>Turns the colour codes of a PIC into RGB and back.</summary>
/// <remarks>
/// Green comes first everywhere but on the Macintosh. The X68000 has five bits a component and a sixth, the lowest, that
/// all three share; its pictures of 15 bits leave that one clear, so their white is 251, as RECOIL shows it.
/// </remarks>
internal static class YanagisawaPicColors {

  /// <summary>The bits of an X68000 palette entry.</summary>
  public const int X68000Bits = 16;

  /// <summary>Whether a pixel is a number in a palette the file brings along.</summary>
  public static bool HasPalette(YanagisawaPicModel model, int depth)
    => depth <= 8 && model is YanagisawaPicModel.X68000 or YanagisawaPicModel.Generic;

  /// <summary>A palette entry as 0xRRGGBB.</summary>
  public static int PaletteToRgb(YanagisawaPicModel model, int bits, int code)
    => model == YanagisawaPicModel.X68000 ? _FromShared(code) : _FromGrb(code, bits, bits, bits);

  /// <summary>A colour the pixels state themselves as 0xRRGGBB.</summary>
  public static int ToRgb(YanagisawaPicModel model, int mode, int depth, int code) => depth switch {
    8 => _FromGrb(code, 3, 3, 2),
    12 => _FromGrb(code, 4, 4, 4),
    15 when model == YanagisawaPicModel.Macintosh => _Pack(_Widen(code >> 10, 5), _Widen(code >> 5 & 31, 5), _Widen(code & 31, 5)),
    15 when _LacksSharedBit(model, mode) => _FromShared(code << 1),
    15 => _FromGrb(code, 5, 5, 5),
    16 when model == YanagisawaPicModel.Pc88Va => _FromGrb(code, 6, 5, 5),
    16 => _FromShared(code),
    24 => _FromGrb(code, 8, 8, 8),
    _ => throw new ArgumentOutOfRangeException(nameof(depth)),
  };

  /// <summary>The code of the closest colour, the very same one for a colour that <see cref="ToRgb"/> gave.</summary>
  public static int FromRgb(YanagisawaPicModel model, int mode, int depth, int rgb) => depth switch {
    8 => _ToGrb(rgb, 3, 3, 2),
    12 => _ToGrb(rgb, 4, 4, 4),
    15 when model == YanagisawaPicModel.Macintosh => _Narrow(rgb >> 16 & 255, 5) << 10 | _Narrow(rgb >> 8 & 255, 5) << 5 | _Narrow(rgb & 255, 5),
    15 when _LacksSharedBit(model, mode) => _ToShared(rgb, 0).Code >> 1,
    15 => _ToGrb(rgb, 5, 5, 5),
    16 when model == YanagisawaPicModel.Pc88Va => _ToGrb(rgb, 6, 5, 5),
    16 => ToX68000(rgb),
    24 => _ToGrb(rgb, 8, 8, 8),
    _ => throw new ArgumentOutOfRangeException(nameof(depth)),
  };

  /// <summary>The closest of the 65536 colours of the X68000.</summary>
  public static int ToX68000(int rgb) {
    var dark = _ToShared(rgb, 0);
    var bright = _ToShared(rgb, 1);
    return bright.Error < dark.Error ? bright.Code : dark.Code;
  }

  private static bool _LacksSharedBit(YanagisawaPicModel model, int mode)
    => model is YanagisawaPicModel.X68000 or YanagisawaPicModel.FmTowns || model == YanagisawaPicModel.Generic && mode == 1;

  private static int _FromShared(int code) {
    var low = code & 1;
    return _Pack(_Widen(code >> 5 & 62 | low, 6), _Widen(code >> 10 & 62 | low, 6), _Widen(code & 62 | low, 6));
  }

  private static (int Code, int Error) _ToShared(int rgb, int low) {
    var error = 0;
    var red = Component(rgb >> 16 & 255);
    var green = Component(rgb >> 8 & 255);
    var blue = Component(rgb & 255);
    return (green << 11 | red << 6 | blue << 1 | low, error);

    int Component(int value) {
      var six = _Narrow(value, 6);
      var five = Math.Min((six - low + 1) >> 1, 31);
      error += Math.Abs((five << 1 | low) - six);
      return five;
    }
  }

  private static int _FromGrb(int code, int green, int red, int blue) => _Pack(
    _Widen(code >> blue & (1 << red) - 1, red),
    _Widen(code >> (red + blue) & (1 << green) - 1, green),
    _Widen(code & (1 << blue) - 1, blue)
  );

  private static int _ToGrb(int rgb, int green, int red, int blue)
    => _Narrow(rgb >> 8 & 255, green) << (red + blue) | _Narrow(rgb >> 16 & 255, red) << blue | _Narrow(rgb & 255, blue);

  private static int _Pack(int red, int green, int blue) => red << 16 | green << 8 | blue;

  /// <summary>Fills eight bits by repeating the ones there are.</summary>
  private static int _Widen(int value, int bits) {
    var result = 0;
    for (var shift = 8 - bits; shift > -bits; shift -= bits)
      result |= shift >= 0 ? value << shift : value >> -shift;

    return result;
  }

  private static int _Narrow(int value, int bits) => (value * ((1 << bits) - 1) + 127) / 255;
}
