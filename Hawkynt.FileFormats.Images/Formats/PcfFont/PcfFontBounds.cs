using System;
using System.Collections.Generic;

namespace FileFormat.PcfFont;

/// <summary>The measures X11 keeps of a glyph: distances from its origin to the edges of its box.</summary>
internal readonly record struct PcfFontMeasure(int Left, int Right, int Advance, int Ascent, int Descent, ushort Attributes) {

  /// <summary>Whether all of it fits the short form of one byte each.</summary>
  public bool IsCompressible
    => _IsShort(this.Left) && _IsShort(this.Right) && _IsShort(this.Advance) && _IsShort(this.Ascent) && _IsShort(this.Descent) && this.Attributes == 0;

  /// <summary>Whether there is nothing in it that could bound anything.</summary>
  public bool IsZero => this is { Left: 0, Right: 0, Advance: 0, Ascent: 0, Descent: 0 };

  private static bool _IsShort(int value) => value is >= sbyte.MinValue and <= sbyte.MaxValue;
}

/// <summary>The least and the greatest measures of a number of glyphs, and what X11 derives from them.</summary>
/// <remarks>After <c>bitmaputil.c</c>, <c>fontink.c</c> and <c>fontaccel.c</c> of bdftopcf.</remarks>
internal sealed class PcfFontBounds {
  private int _seen;
  private int _backward;

  public PcfFontMeasure Least { get; private set; }
  public PcfFontMeasure Greatest { get; private set; }

  /// <summary>The furthest any glyph reaches past where the pen goes next.</summary>
  public int Overlap { get; private set; }

  /// <summary>Whether more glyphs move the pen to the left than to the right.</summary>
  public bool IsRightToLeft { get; private set; }

  public bool IsConstant => this.Least == this.Greatest;

  public static PcfFontBounds Of(IEnumerable<PcfFontMeasure> measures) {
    var result = new PcfFontBounds();
    var (least, greatest, any) = (default(PcfFontMeasure), default(PcfFontMeasure), false);
    var (common, all) = (ushort.MaxValue, (ushort)0);
    foreach (var measure in measures) {
      common &= measure.Attributes;
      all |= measure.Attributes;
      var overlap = measure.Right - measure.Advance;
      result.Overlap = result._seen++ == 0 ? overlap : Math.Max(result.Overlap, overlap);
      if (measure.Advance < 0)
        ++result._backward;
      if (measure.IsZero)
        continue;

      least = any ? _Combine(least, measure, Math.Min) : measure;
      greatest = any ? _Combine(greatest, measure, Math.Max) : measure;
      any = true;
    }

    result.Least = least with { Attributes = result._seen == 0 ? (ushort)0 : common };
    result.Greatest = greatest with { Attributes = all };
    result.IsRightToLeft = result._backward > result._seen - result._backward;
    return result;
  }

  private static PcfFontMeasure _Combine(PcfFontMeasure a, PcfFontMeasure b, Func<int, int, int> pick)
    => new(pick(a.Left, b.Left), pick(a.Right, b.Right), pick(a.Advance, b.Advance), pick(a.Ascent, b.Ascent), pick(a.Descent, b.Descent), 0);

  /// <summary>The measures of a glyph's box.</summary>
  public static PcfFontMeasure BoxOf(PcfFontGlyph glyph) {
    var box = glyph.Box;
    return new(box.X, box.X + box.Width, glyph.Advance, box.Y + box.Height, -box.Y, glyph.Attributes);
  }

  /// <summary>The measures of the smallest box around a glyph's lit pixels.</summary>
  public static PcfFontMeasure InkOf(PcfFontGlyph glyph) {
    var box = glyph.Box;
    var stride = box.Stride(1);
    var (left, right, top, bottom) = (box.Width, -1, -1, -1);
    for (var index = 0; index < glyph.Bitmap.Length; ++index) {
      var bits = glyph.Bitmap[index];
      if (bits == 0)
        continue;

      var (row, column) = Math.DivRem(index, stride);
      if (top < 0)
        top = row;
      bottom = row;
      left = Math.Min(left, column * 8 + byte.LeadingZeroCount(bits));
      right = Math.Max(right, column * 8 + 7 - byte.TrailingZeroCount(bits));
    }

    return top < 0
      ? new(box.X, box.X, glyph.Advance, 0, 0, glyph.Attributes)
      : new(box.X + left, box.X + right + 1, glyph.Advance, box.Y + box.Height - top, bottom + 1 - box.Height - box.Y, glyph.Attributes);
  }
}
