using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>What a pattern does beyond its own edge, with the numbers EMF+ gives the kinds.</summary>
internal enum EmfWrapMode { Tile = 0, TileFlipX = 1, TileFlipY = 2, TileFlipXY = 3, Clamp = 4 }

/// <summary>Mixes colours.</summary>
internal static class EmfColours {

  public static Rgba32 Mix(Rgba32 from, Rgba32 to, double share, bool linear = false) {
    share = Math.Clamp(share, 0, 1);
    return new(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B), _Mix(from.A, to.A, share));

    byte Channel(byte a, byte b) => linear
      ? (byte)Math.Round(255 * Math.Pow(Math.Pow(a / 255.0, 2.2) * (1 - share) + Math.Pow(b / 255.0, 2.2) * share, 1 / 2.2))
      : _Mix(a, b, share);
  }

  private static byte _Mix(byte a, byte b, double share) => (byte)Math.Round(a + (b - a) * share);

  /// <summary>The colour as it looks on white paper.</summary>
  public static Rgba32 OnPaper(Rgba32 colour) => colour.A == 255 ? colour : new(_Mix(255, colour.R, colour.A / 255.0), _Mix(255, colour.G, colour.A / 255.0), _Mix(255, colour.B, colour.A / 255.0), 255);

  /// <summary>Brings a position into one tile and says whether that tile is mirrored.</summary>
  public static double Wrap(double position, double size, bool mirrors) {
    var tile = Math.Floor(position / size);
    var within = position - tile * size;
    return mirrors && ((long)tile & 1) != 0 ? size - within : within;
  }
}

/// <summary>The colour ramp of a gradient brush: evenly mixed, bent by factors, or given colour by colour.</summary>
internal sealed record EmfRamp(double[] Positions, double[] Factors, Rgba32[] Colours) {

  public static EmfRamp Even { get; } = new([], [], []);

  /// <summary>The colour at a position between the two ends.</summary>
  public Rgba32 At(double position, Rgba32 from, Rgba32 to, bool linear) {
    if (this.Positions.Length == 0)
      return EmfColours.Mix(from, to, position, linear);

    var (index, share) = this._Find(position);
    var next = Math.Min(index + 1, this.Positions.Length - 1);
    return this.Colours.Length > 0
      ? EmfColours.Mix(this.Colours[index], this.Colours[next], share, linear)
      : EmfColours.Mix(from, to, this.Factors[index] + (this.Factors[next] - this.Factors[index]) * share, linear);
  }

  private (int Index, double Share) _Find(double position) {
    for (var i = 1; i < this.Positions.Length; ++i)
      if (position < this.Positions[i]) {
        var span = this.Positions[i] - this.Positions[i - 1];
        return (i - 1, span <= 0 ? 0 : Math.Clamp((position - this.Positions[i - 1]) / span, 0, 1));
      }

    return (this.Positions.Length - 1, 0);
  }
}

/// <summary>A ramp from the left to the right edge of a box, repeated beyond it.</summary>
internal sealed class EmfLinearPaint(Matrix2D toBrush, double left, double width, bool mirrors, Rgba32 from, Rgba32 to, EmfRamp ramp, bool linear) : VectorPaint {

  public override Rgba32 At(double x, double y) {
    var (u, _) = toBrush.Apply(x, y);
    return ramp.At(width == 0 ? 0 : EmfColours.Wrap((u - left) / width, 1, mirrors), from, to, linear);
  }
}

/// <summary>A ramp from the outline of a shape to a point in it.</summary>
/// <remarks>
/// The outline is cut into lines, and each makes a triangle with the centre. In a triangle the
/// position runs from nought on the outline to one at the centre, and the outline's colour from
/// that of the one corner to that of the other.
/// </remarks>
internal sealed class EmfPathPaint(
  Matrix2D toBrush,
  IReadOnlyList<(double X0, double Y0, double X1, double Y1, Rgba32 From, Rgba32 To)> edges,
  (double X, double Y) centre,
  Rgba32 centreColour,
  (double X, double Y) focus,
  EmfRamp ramp,
  bool linear,
  EmfWrapMode wrap,
  (double X, double Y, double Width, double Height) box
) : VectorPaint {

  public override Rgba32 At(double x, double y) {
    var (u, v) = toBrush.Apply(x, y);
    if (wrap != EmfWrapMode.Clamp && box is { Width: > 0, Height: > 0 }) {
      u = box.X + EmfColours.Wrap(u - box.X, box.Width, wrap is EmfWrapMode.TileFlipX or EmfWrapMode.TileFlipXY);
      v = box.Y + EmfColours.Wrap(v - box.Y, box.Height, wrap is EmfWrapMode.TileFlipY or EmfWrapMode.TileFlipXY);
    }

    foreach (var (x0, y0, x1, y1, from, to) in edges) {
      var (ax, ay, bx, by, px, py) = (x0 - centre.X, y0 - centre.Y, x1 - centre.X, y1 - centre.Y, u - centre.X, v - centre.Y);
      var area = ax * by - ay * bx;
      if (Math.Abs(area) < 1e-12)
        continue;

      var first = (px * by - py * bx) / area;
      var second = (ax * py - ay * px) / area;
      var outward = first + second;
      if (first < -1e-6 || second < -1e-6 || outward > 1 + 1e-6)
        continue;

      var edge = EmfColours.Mix(from, to, outward <= 0 ? 0 : second / outward, linear);
      return ramp.At(this._Position(px, py, outward), edge, centreColour, linear);
    }

    return default;
  }

  /// <summary>How far in a point is, where everything within the focus counts as the centre.</summary>
  private double _Position(double px, double py, double outward) {
    if (focus is { X: <= 0, Y: <= 0 } || outward <= 0)
      return 1 - outward;

    // The focus is the outline shrunk by one factor across and another down; along the ray through
    // the point the two edges lie at one and at the share the shrinking leaves of that direction.
    var length = Math.Sqrt(px * px + py * py);
    var (sx, sy) = (Math.Max(focus.X, 1e-6), Math.Max(focus.Y, 1e-6));
    var share = Math.Min(1, length / Math.Sqrt(px * px / (sx * sx) + py * py / (sy * sy)));
    return share >= 1 ? 1 : Math.Clamp((1 - outward) / (1 - share), 0, 1);
  }
}

/// <summary>An eight by eight pattern in two colours, fixed to the pixels of the surface.</summary>
internal sealed class EmfHatchPaint(int style, Rgba32 front, Rgba32 back, int originX, int originY) : VectorPaint {

  public override Rgba32 At(double x, double y) {
    var row = _Rows[style * 8 + (7 - (((int)Math.Floor(y) - originY) & 7))];
    return (row & (0x80 >> (((int)Math.Floor(x) - originX) & 7))) != 0 ? front : back;
  }

  /// <summary>How many patterns there are.</summary>
  public const int Count = 53;

  /// <summary>The patterns in the order EMF+ numbers them, the first six of which are GDI's as well. Last row first.</summary>
  private static ReadOnlySpan<byte> _Rows => [
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, // Horizontal
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, // Vertical
    0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80, // ForwardDiagonal
    0x80, 0x40, 0x20, 0x10, 0x08, 0x04, 0x02, 0x01, // BackwardDiagonal
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0xFF, // Cross
    0x81, 0x42, 0x24, 0x18, 0x18, 0x24, 0x42, 0x81, // DiagonalCross
    0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x80, // 05Percent
    0x00, 0x08, 0x00, 0x80, 0x00, 0x08, 0x00, 0x80, // 10Percent
    0x00, 0x22, 0x00, 0x88, 0x00, 0x22, 0x00, 0x88, // 20Percent
    0x22, 0x88, 0x22, 0x88, 0x22, 0x88, 0x22, 0x88, // 25Percent
    0x11, 0xAA, 0x44, 0xAA, 0x11, 0xAA, 0x44, 0xAA, // 30Percent
    0x15, 0xAA, 0x55, 0xAA, 0x51, 0xAA, 0x55, 0xAA, // 40Percent
    0x55, 0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55, 0xAA, // 50Percent
    0x55, 0xBB, 0x55, 0xEE, 0x55, 0xBB, 0x55, 0xEE, // 60Percent
    0xDD, 0x77, 0xDD, 0x77, 0xDD, 0x77, 0xDD, 0x77, // 70Percent
    0xFF, 0xDD, 0xFF, 0x77, 0xFF, 0xDD, 0xFF, 0x77, // 75Percent
    0xFF, 0xFE, 0xFF, 0xEF, 0xFF, 0xFE, 0xFF, 0xEF, // 80Percent
    0x7F, 0xFF, 0xFF, 0xFF, 0xF7, 0xFF, 0xFF, 0xFF, // 90Percent
    0x11, 0x22, 0x44, 0x88, 0x11, 0x22, 0x44, 0x88, // LightDownwardDiagonal
    0x88, 0x44, 0x22, 0x11, 0x88, 0x44, 0x22, 0x11, // LightUpwardDiagonal
    0x99, 0x33, 0x66, 0xCC, 0x99, 0x33, 0x66, 0xCC, // DarkDownwardDiagonal
    0x99, 0xCC, 0x66, 0x33, 0x99, 0xCC, 0x66, 0x33, // DarkUpwardDiagonal
    0x83, 0x07, 0x0E, 0x1C, 0x38, 0x70, 0xE0, 0xC1, // WideDownwardDiagonal
    0xC1, 0xE0, 0x70, 0x38, 0x1C, 0x0E, 0x07, 0x83, // WideUpwardDiagonal
    0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, // LightVertical
    0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, // LightHorizontal
    0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, // NarrowVertical
    0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, // NarrowHorizontal
    0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, // DarkVertical
    0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF, // DarkHorizontal
    0x00, 0x00, 0x11, 0x22, 0x44, 0x88, 0x00, 0x00, // DashedDownwardDiagonal
    0x00, 0x00, 0x88, 0x44, 0x22, 0x11, 0x00, 0x00, // DashedUpwardDiagonal
    0x00, 0x00, 0x00, 0x0F, 0x00, 0x00, 0x00, 0xF0, // DashedHorizontal
    0x08, 0x08, 0x08, 0x08, 0x80, 0x80, 0x80, 0x80, // DashedVertical
    0x04, 0x20, 0x01, 0x10, 0x02, 0x40, 0x08, 0x80, // SmallConfetti
    0x8D, 0x0C, 0xC0, 0xD8, 0x1B, 0x03, 0x30, 0xB1, // LargeConfetti
    0x18, 0x24, 0x42, 0x81, 0x18, 0x24, 0x42, 0x81, // ZigZag
    0xC0, 0x25, 0x18, 0x00, 0xC0, 0x25, 0x18, 0x00, // Wave
    0x81, 0x42, 0x24, 0x18, 0x08, 0x04, 0x02, 0x01, // DiagonalBrick
    0x08, 0x08, 0x08, 0xFF, 0x80, 0x80, 0x80, 0xFF, // HorizontalBrick
    0x51, 0x22, 0x14, 0x88, 0x45, 0x22, 0x54, 0x88, // Weave
    0xF0, 0xF0, 0xF0, 0xF0, 0x55, 0xAA, 0x55, 0xAA, // Plaid
    0x80, 0x01, 0x80, 0x00, 0x10, 0x08, 0x10, 0x00, // Divot
    0x00, 0x80, 0x00, 0x80, 0x00, 0x80, 0x00, 0xAA, // DottedGrid
    0x00, 0x22, 0x00, 0x08, 0x00, 0x22, 0x00, 0x80, // DottedDiamond
    0x01, 0x01, 0x02, 0x0C, 0x30, 0x48, 0x84, 0x03, // Shingle
    0x99, 0xFF, 0x66, 0xFF, 0x99, 0xFF, 0x66, 0xFF, // Trellis
    0xF8, 0xF8, 0x98, 0x77, 0x8F, 0x8F, 0x89, 0x77, // Sphere
    0x88, 0x88, 0x88, 0xFF, 0x88, 0x88, 0x88, 0xFF, // SmallGrid
    0x99, 0x66, 0x66, 0x99, 0x99, 0x66, 0x66, 0x99, // SmallCheckerBoard
    0x0F, 0x0F, 0x0F, 0x0F, 0xF0, 0xF0, 0xF0, 0xF0, // LargeCheckerBoard
    0x01, 0x82, 0x44, 0x28, 0x10, 0x28, 0x44, 0x82, // OutlinedDiamond
    0x00, 0x10, 0x38, 0x7C, 0xFE, 0x7C, 0x38, 0x10 // SolidDiamond
  ];
}

/// <summary>A picture laid on the surface, or a pattern made of one.</summary>
/// <remarks>
/// Enlarged, the colour between two pixels is mixed from both. Reduced, up to eight by eight places
/// of the area a surface pixel covers are looked at. At its own size every pixel is the picture's.
/// </remarks>
internal sealed class EmfImagePaint : VectorPaint {

  private readonly byte[] _pixels;
  private readonly int _width, _height, _left, _top, _right, _bottom, _across, _down;
  private readonly Matrix2D _toImage;
  private readonly EmfWrapMode _wrap;
  private readonly bool _nearest;

  /// <param name="image">The picture, in <see cref="PixelFormat.Rgba32"/>.</param>
  /// <param name="toImage">Brings a place on the surface to one in the picture.</param>
  /// <param name="wrap">What lies beyond the picture's edge; clamped, its last pixels carry on.</param>
  /// <param name="part">The part of the picture that may be looked at.</param>
  /// <param name="nearest">Whether pixels keep their edges when enlarged.</param>
  public EmfImagePaint(RawImage image, Matrix2D toImage, EmfWrapMode wrap, (double X, double Y, double Width, double Height)? part = null, bool nearest = false) {
    (this._pixels, this._width, this._height, this._toImage, this._wrap, this._nearest) = (image.PixelData, image.Width, image.Height, toImage, wrap, nearest);
    var (x, y, width, height) = part ?? (0, 0, image.Width, image.Height);
    this._left = (int)Math.Clamp(Math.Floor(Math.Min(x, x + width) + 1e-6), 0, image.Width - 1);
    this._top = (int)Math.Clamp(Math.Floor(Math.Min(y, y + height) + 1e-6), 0, image.Height - 1);
    this._right = (int)Math.Clamp(Math.Ceiling(Math.Max(x, x + width) - 1e-6) - 1, this._left, image.Width - 1);
    this._bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(y, y + height) - 1e-6) - 1, this._top, image.Height - 1);
    this._across = _Places(Math.Sqrt(toImage.A * toImage.A + toImage.B * toImage.B));
    this._down = _Places(Math.Sqrt(toImage.C * toImage.C + toImage.D * toImage.D));
  }

  private static int _Places(double step) => step <= 1.001 || double.IsNaN(step) ? 1 : (int)Math.Min(8, Math.Ceiling(step));

  public override Rgba32 At(double x, double y) {
    double r = 0, g = 0, b = 0, a = 0;
    for (var j = 0; j < this._down; ++j)
      for (var i = 0; i < this._across; ++i) {
        var (u, v) = this._toImage.Apply(x - 0.5 + (i + 0.5) / this._across, y - 0.5 + (j + 0.5) / this._down);
        this._Add(u, v, ref r, ref g, ref b, ref a);
      }

    var count = this._down * this._across;
    return a <= 0 ? default : new(_Byte(r / a), _Byte(g / a), _Byte(b / a), _Byte(a / count));
  }

  private static byte _Byte(double value) => (byte)Math.Clamp((int)(value + 0.5), 0, 255);

  private void _Add(double u, double v, ref double r, ref double g, ref double b, ref double a) {
    if (this._nearest || this._across > 2 && this._down > 2) {
      this._Pixel(Math.Floor(u + 1e-9), Math.Floor(v + 1e-9), 1, ref r, ref g, ref b, ref a);
      return;
    }

    var (left, top) = (Math.Floor(u - 0.5 + 1e-9), Math.Floor(v - 0.5 + 1e-9));
    var (fx, fy) = (Math.Max(0, u - 0.5 - left), Math.Max(0, v - 0.5 - top));
    this._Pixel(left, top, (1 - fx) * (1 - fy), ref r, ref g, ref b, ref a);
    this._Pixel(left + 1, top, fx * (1 - fy), ref r, ref g, ref b, ref a);
    this._Pixel(left, top + 1, (1 - fx) * fy, ref r, ref g, ref b, ref a);
    this._Pixel(left + 1, top + 1, fx * fy, ref r, ref g, ref b, ref a);
  }

  private void _Pixel(double x, double y, double weight, ref double r, ref double g, ref double b, ref double a) {
    if (weight < 1e-6)
      return;

    int column, row;
    if (this._wrap == EmfWrapMode.Clamp) {
      column = (int)Math.Clamp(x, this._left, this._right);
      row = (int)Math.Clamp(y, this._top, this._bottom);
    } else {
      column = _Tiled(x, this._width, this._wrap is EmfWrapMode.TileFlipX or EmfWrapMode.TileFlipXY);
      row = _Tiled(y, this._height, this._wrap is EmfWrapMode.TileFlipY or EmfWrapMode.TileFlipXY);
    }

    var at = (row * this._width + column) * 4;
    var alpha = this._pixels[at + 3] * weight;
    r += this._pixels[at] * alpha;
    g += this._pixels[at + 1] * alpha;
    b += this._pixels[at + 2] * alpha;
    a += alpha;
  }

  private static int _Tiled(double position, int size, bool mirrors)
    => (int)Math.Clamp(Math.Floor(EmfColours.Wrap(position + 0.5, size, mirrors)), 0, size - 1);
}

/// <summary>Puts a paint's colour in the place of what is there, transparency included.</summary>
internal sealed class EmfCopyPaint(VectorPaint paint) : VectorPaint {
  public override bool Replaces => true;
  public override Rgba32 At(double x, double y) => paint.At(x, y);
}

/// <summary>Computes each bit from those of a pattern, a source and the surface.</summary>
/// <param name="operation">
/// The result for each of the eight combinations: bit four times the pattern's bit plus two times
/// the source's plus the surface's. It is the third byte of a Windows raster operation code.
/// </param>
/// <param name="pattern">The brush, where the operation asks for one.</param>
/// <param name="source">The picture, where the operation asks for one.</param>
internal sealed class EmfRasterPaint(byte operation, VectorPaint? pattern, VectorPaint? source) : VectorPaint {

  public const byte SourceCopy = 0xCC;
  public const byte PatternCopy = 0xF0;
  public const byte Nothing = 0xAA;

  public override bool Replaces => true;

  public override Rgba32 At(double x, double y) => this.Onto(x, y, default);

  public override Rgba32 Onto(double x, double y, Rgba32 below) {
    // A brush with holes leaves the surface alone where it has them.
    var p = pattern?.At(x, y) ?? new(0, 0, 0, 255);
    var s = source?.At(x, y) ?? new(0, 0, 0, 255);
    if (p.A == 0 || s.A == 0)
      return below;

    var d = EmfColours.OnPaper(below);
    return new(this._Combine(p.R, s.R, d.R), this._Combine(p.G, s.G, d.G), this._Combine(p.B, s.B, d.B), 255);
  }

  private byte _Combine(byte p, byte s, byte d) {
    var result = 0;
    for (var i = 0; i < 8; ++i)
      if ((operation & (1 << i)) != 0)
        result |= ((i & 4) != 0 ? p : ~p) & ((i & 2) != 0 ? s : ~s) & ((i & 1) != 0 ? d : ~d);

    return (byte)result;
  }

  /// <summary>The code for a two-operand mode, whose operands are the pattern and the surface.</summary>
  public static byte OfMode(uint mode) => mode is >= 1 and <= 16 ? _Modes[(int)mode - 1] : PatternCopy;

  private static ReadOnlySpan<byte> _Modes => [0x00, 0x05, 0x0A, 0x0F, 0x50, 0x55, 0x5A, 0x5F, 0xA0, 0xA5, 0xAA, 0xAF, 0xF0, 0xF5, 0xFA, 0xFF];
}

/// <summary>A paint that chooses between two by a mask picture.</summary>
internal sealed class EmfMaskedPaint(VectorPaint mask, VectorPaint set, VectorPaint clear) : VectorPaint {
  public override bool Replaces => true;
  public override Rgba32 At(double x, double y) => this.Onto(x, y, default);
  public override Rgba32 Onto(double x, double y, Rgba32 below) => (mask.At(x, y).R >= 128 ? set : clear).Onto(x, y, below);
}

/// <summary>Colours running from corner to corner of a triangle, or across a box.</summary>
internal sealed class EmfBlendPaint(Matrix2D toShares, Rgba32 origin, Rgba32 first, Rgba32 second) : VectorPaint {
  public override Rgba32 At(double x, double y) {
    var (u, v) = toShares.Apply(x, y);
    (u, v) = (Math.Clamp(u, 0, 1), Math.Clamp(v, 0, 1));
    var rest = Math.Max(0, 1 - u - v);
    return new(Channel(origin.R, first.R, second.R), Channel(origin.G, first.G, second.G), Channel(origin.B, first.B, second.B), 255);

    byte Channel(byte a, byte b, byte c) => (byte)Math.Clamp((int)(a * rest + b * u + c * v + 0.5), 0, 255);
  }
}
