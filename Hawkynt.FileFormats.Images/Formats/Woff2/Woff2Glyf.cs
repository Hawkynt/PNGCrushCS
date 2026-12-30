using System;

namespace FileFormat.Woff2;

/// <summary>The marks of the <c>glyf</c> table and of its form in a WOFF2 file, which the two directions share.</summary>
internal static class Woff2Glyf {

  /// <summary>Streams of the packed form: contour counts, point counts, flags, coordinates, composites, boxes and instructions.</summary>
  public const int Streams = 7;

  /// <summary>Bytes before the streams: version, options, glyph count and index format of two bytes each, and seven lengths.</summary>
  public const int HeaderSize = 8 + Streams * 4;

  /// <summary>The option that says a bitmap of overlapping glyphs follows the streams.</summary>
  public const int OverlapBitmap = 1;

  /// <summary>What a simple glyph starts with: the count of its contours and its box.</summary>
  public const int GlyphHeader = 10;

  // Flags of a point.
  public const int OnCurve = 0x01, XShort = 0x02, YShort = 0x04, Repeat = 0x08;
  public const int XSameOrPositive = 0x10, YSameOrPositive = 0x20, Overlap = 0x40;

  // Flags of a component.
  private const int _ArgsAreWords = 0x0001, _HaveScale = 0x0008, _MoreComponents = 0x0020;
  private const int _HaveXAndYScale = 0x0040, _HaveTwoByTwo = 0x0080, _HaveInstructions = 0x0100;

  /// <summary>Bytes the bitmap of boxes takes, which is made of whole 32-bit words.</summary>
  public static int BoxBitmapSize(int glyphs) => (glyphs + 31) >> 5 << 2;

  /// <summary>Takes the components of a composite glyph, whose end shows only in their own flags.</summary>
  public static ReadOnlySpan<byte> Components(ref Woff2Cursor source, out bool instructions) {
    var rest = source.Rest;
    var look = new Woff2Cursor(rest);
    instructions = false;
    int flags;
    do {
      flags = look.U16();
      instructions |= (flags & _HaveInstructions) != 0;
      var arguments = (flags & _ArgsAreWords) != 0 ? 4 : 2;
      var transform = (flags & _HaveScale) != 0 ? 2 : (flags & _HaveXAndYScale) != 0 ? 4 : (flags & _HaveTwoByTwo) != 0 ? 8 : 0;
      look.Take((uint)(2 + arguments + transform));
    } while ((flags & _MoreComponents) != 0);

    return source.Take((uint)look.Position);
  }
}
