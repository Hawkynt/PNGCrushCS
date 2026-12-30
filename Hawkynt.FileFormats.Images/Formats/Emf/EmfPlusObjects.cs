using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>A path object, kept as points with the numbers and kinds the file gives them.</summary>
internal sealed record EmfPlusPath((double X, double Y)[] Points, byte[] Types) {

  private const byte _Start = 0, _Line = 1, _Bezier = 3, _Closes = 0x80;

  public static EmfPlusPath Read(ref EmfCursor data) {
    data.Skip(4);
    var count = data.U32();
    var flags = data.U32();
    var points = ReadPoints(ref data, count, (flags & 0x800) != 0, (flags & 0x4000) != 0);
    var types = new byte[points.Length];
    if ((flags & 0x1000) == 0) {
      data.Bytes(types.Length).CopyTo(types);
      return new(points, types);
    }

    // Runs of one kind: the lower six bits of the first byte count, the second is the kind.
    for (var at = 0; at < types.Length;) {
      var (run, type) = (data.U8() & 0x3F, data.U8());
      if (run == 0 || run > types.Length - at)
        throw new InvalidDataException("The kinds of a path's points do not add up to the points it has.");

      types.AsSpan(at, run).Fill(type);
      at += run;
    }

    return new(points, types);
  }

  /// <summary>Reads points as floating numbers, as 16-bit whole ones, or as steps from the point before.</summary>
  public static (double X, double Y)[] ReadPoints(ref EmfCursor data, uint count, bool steps, bool small) {
    if (count > (uint)(data.Remaining / (steps ? 2 : small ? 4 : 8)))
      throw new InvalidDataException($"A metafile record announces {count} points and is too short for them.");

    var points = new (double X, double Y)[count];
    double x = 0, y = 0;
    for (var i = 0; i < points.Length; ++i) {
      if (steps) {
        x += _Step(ref data);
        y += _Step(ref data);
        points[i] = (x, y);
      } else
        points[i] = small ? data.Point(true) : data.PointF();
    }

    return points;
  }

  /// <summary>A step of seven bits, or of fifteen where the topmost bit is set, higher byte first.</summary>
  private static int _Step(ref EmfCursor data) {
    var first = data.U8();
    return (first & 0x80) == 0 ? (sbyte)(first << 1) >> 1 : (short)(((first & 0x7F) << 8 | data.U8()) << 1) >> 1;
  }

  public EmfPath ToPath() {
    var path = new EmfPath();
    for (var i = 0; i < this.Points.Length; ++i) {
      switch (this.Types[i] & 7) {
        case _Start:
          path.MoveTo(this.Points[i]);
          break;
        case _Line:
          path.LineTo(this.Points[i]);
          break;
        case _Bezier when i + 2 < this.Points.Length:
          path.CurveTo(this.Points[i], this.Points[i + 1], this.Points[i + 2]);
          i += 2;
          break;
        default:
          throw new InvalidDataException($"A path has a point of kind {this.Types[i] & 7} where none can stand.");
      }

      if ((this.Types[i] & _Closes) != 0)
        path.Close();
    }

    return path;
  }

  /// <summary>The outline as lines that know which points they lie between and how far along.</summary>
  public IEnumerable<((double X, double Y) From, (double X, double Y) To, double Start, double End, int Last)> Edges() {
    const int pieces = 16;
    var first = 0;
    for (var i = 0; i < this.Points.Length; ++i) {
      switch (this.Types[i] & 7) {
        case _Start:
          if (i > first)
            yield return (this.Points[i - 1], this.Points[first], i - 1, first, i - 1);

          first = i;
          continue;
        case _Bezier when i > 0 && i + 2 < this.Points.Length:
          var (p0, p1, p2, p3) = (this.Points[i - 1], this.Points[i], this.Points[i + 1], this.Points[i + 2]);
          var before = p0;
          for (var piece = 1; piece <= pieces; ++piece) {
            var t = (double)piece / pieces;
            var s = 1 - t;
            var next = (
              s * s * s * p0.X + 3 * s * s * t * p1.X + 3 * s * t * t * p2.X + t * t * t * p3.X,
              s * s * s * p0.Y + 3 * s * s * t * p1.Y + 3 * s * t * t * p2.Y + t * t * t * p3.Y
            );
            yield return (before, next, i - 1 + 3 * (t - 1.0 / pieces), i - 1 + 3 * t, i + 2);
            before = next;
          }

          i += 2;
          continue;
        default:
          if (i > 0)
            yield return (this.Points[i - 1], this.Points[i], i - 1, i, i);
          continue;
      }
    }

    if (this.Points.Length > first + 1)
      yield return (this.Points[^1], this.Points[first], this.Points.Length - 1, first, this.Points.Length - 1);
  }
}

/// <summary>A brush: what colour an area gets, once it is known where the area lies.</summary>
internal abstract class EmfPlusBrush {

  private const uint _HasPath = 1, _HasTransform = 2, _HasPresets = 4, _HasBlend = 8, _HasFocus = 0x40, _IsLinear = 0x80;

  /// <param name="surface">What is drawn on.</param>
  /// <param name="world">From the coordinates of the drawing to those of the surface.</param>
  /// <param name="origin">Where patterns of pixels begin.</param>
  public abstract VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin);

  public static EmfPlusBrush Read(ref EmfCursor data) {
    data.Skip(4);
    var type = data.U32();
    switch (type) {
      case 0:
        return new Solid(data.Argb());
      case 1: {
        var style = data.U32();
        var (front, back) = (data.Argb(), data.Argb());
        return style < EmfHatchPaint.Count ? new Hatch((int)style, front, back) : throw new InvalidDataException($"A brush has the hatch {style}, which does not exist.");
      }
      case 2: {
        var flags = data.U32();
        var wrap = _Wrap(ref data);
        var transform = _Transform(ref data, flags);
        return new Texture(data.Remaining > 0 ? EmfPlusImage.Read(ref data) : throw new InvalidDataException("A brush made of a picture has none."), transform, wrap);
      }
      case 3: {
        var flags = data.U32();
        var wrap = _Wrap(ref data);
        var centre = data.Argb();
        var point = data.PointF();
        var colours = new Rgba32[data.Count(4)];
        for (var i = 0; i < colours.Length; ++i)
          colours[i] = data.Argb();

        EmfPlusPath path;
        if ((flags & _HasPath) != 0) {
          var part = new EmfCursor(data.Bytes(data.I32()));
          path = EmfPlusPath.Read(ref part);
        } else {
          var points = EmfPlusPath.ReadPoints(ref data, data.U32(), false, false);
          var types = new byte[points.Length];
          types.AsSpan(Math.Min(1, types.Length)).Fill(1);
          path = new(points, types);
        }

        var transform = _Transform(ref data, flags);
        var ramp = _Ramp(ref data, flags);
        (double X, double Y) focus = default;
        if ((flags & _HasFocus) != 0) {
          data.Skip(4);
          focus = data.PointF();
        }

        return new Shape(path, colours.Length == 0 ? [centre] : colours, centre, point, focus, transform, ramp, wrap, (flags & _IsLinear) != 0);
      }
      case 4: {
        var flags = data.U32();
        var wrap = _Wrap(ref data);
        var box = (data.F32(), data.F32(), data.F32(), data.F32());
        var (from, to) = (data.Argb(), data.Argb());
        data.Skip(8);
        var transform = _Transform(ref data, flags);
        return new Linear(box, from, to, transform, _Ramp(ref data, flags), wrap, (flags & _IsLinear) != 0);
      }
      default:
        throw new InvalidDataException($"A brush is of kind {type}, which does not exist.");
    }
  }

  private static EmfWrapMode _Wrap(ref EmfCursor data) {
    var mode = data.U32();
    return mode <= 4 ? (EmfWrapMode)mode : throw new InvalidDataException($"A brush repeats in way {mode}, which does not exist.");
  }

  private static Matrix2D _Transform(ref EmfCursor data, uint flags) => (flags & _HasTransform) != 0 ? data.Matrix() : Matrix2D.Identity;

  private static EmfRamp _Ramp(ref EmfCursor data, uint flags) {
    if ((flags & (_HasPresets | _HasBlend)) == 0)
      return EmfRamp.Even;

    var positions = new double[data.Count(8)];
    for (var i = 0; i < positions.Length; ++i)
      positions[i] = data.F32();

    if ((flags & _HasPresets) != 0) {
      var colours = new Rgba32[positions.Length];
      for (var i = 0; i < colours.Length; ++i)
        colours[i] = data.Argb();
      return new(positions, [], colours);
    }

    var factors = new double[positions.Length];
    for (var i = 0; i < factors.Length; ++i)
      factors[i] = data.F32();
    return new(positions, factors, []);
  }

  /// <summary>One colour.</summary>
  public sealed class Solid(Rgba32 colour) : EmfPlusBrush {
    public override VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin) => VectorPaint.Solid(colour);
  }

  private sealed class Hatch(int style, Rgba32 front, Rgba32 back) : EmfPlusBrush {
    public override VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin) => new EmfHatchPaint(style, front, back, origin.X, origin.Y);
  }

  private sealed class Texture(EmfPlusImage image, Matrix2D transform, EmfWrapMode wrap) : EmfPlusBrush {
    public override VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin) {
      var picture = image.ToPixels(surface);
      if (transform.Then(world).Inverse is not { } inverse)
        return VectorPaint.Solid(default);

      // Clamped, such a brush paints the picture once and nothing around it.
      var paint = new EmfImagePaint(picture, inverse, wrap);
      return wrap == EmfWrapMode.Clamp ? new Once(paint, inverse, picture.Width, picture.Height) : paint;
    }

    private sealed class Once(VectorPaint paint, Matrix2D toImage, double width, double height) : VectorPaint {
      public override Rgba32 At(double x, double y) {
        var (u, v) = toImage.Apply(x, y);
        return u >= 0 && v >= 0 && u < width && v < height ? paint.At(x, y) : default;
      }
    }
  }

  private sealed class Linear((double X, double Y, double Width, double Height) box, Rgba32 from, Rgba32 to, Matrix2D transform, EmfRamp ramp, EmfWrapMode wrap, bool linear) : EmfPlusBrush {
    public override VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin)
      => transform.Then(world).Inverse is { } inverse
        ? new EmfLinearPaint(inverse, box.X, box.Width, wrap is EmfWrapMode.TileFlipX or EmfWrapMode.TileFlipXY, from, to, ramp, linear)
        : VectorPaint.Solid(from);
  }

  private sealed class Shape(EmfPlusPath path, Rgba32[] colours, Rgba32 centre, (double X, double Y) point, (double X, double Y) focus, Matrix2D transform, EmfRamp ramp, EmfWrapMode wrap, bool linear) : EmfPlusBrush {

    public override VectorPaint Paint(EmfSurface surface, Matrix2D world, (int X, int Y) origin) {
      if (transform.Then(world).Inverse is not { } inverse || path.Points.Length < 2)
        return VectorPaint.Solid(default);

      var edges = new List<(double, double, double, double, Rgba32, Rgba32)>();
      double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
      foreach (var (from, to, start, end, last) in path.Edges()) {
        edges.Add((from.X, from.Y, to.X, to.Y, this._Colour(start, last), this._Colour(end, last)));
        (left, top) = (Math.Min(left, Math.Min(from.X, to.X)), Math.Min(top, Math.Min(from.Y, to.Y)));
        (right, bottom) = (Math.Max(right, Math.Max(from.X, to.X)), Math.Max(bottom, Math.Max(from.Y, to.Y)));
      }

      surface.CountWork((long)edges.Count * surface.Width * surface.Height / 8);
      return new EmfPathPaint(inverse, edges, point, centre, focus, ramp, linear, wrap, (left, top, right - left, bottom - top));
    }

    /// <summary>The colour between two points of the outline; the last one given goes for all points after it.</summary>
    private Rgba32 _Colour(double position, int last) {
      var index = (int)Math.Floor(position);
      return EmfColours.Mix(At(index), At(Math.Min(index + 1, Math.Max(last, index))), position - index);

      Rgba32 At(int i) => colours[Math.Min(i, colours.Length - 1)];
    }
  }
}

/// <summary>A picture object: pixels, or a metafile to be played.</summary>
internal sealed class EmfPlusImage {

  private RawImage? _pixels;

  /// <summary>The pixels, where the object has some of its own.</summary>
  public RawImage? Pixels => this.Metafile == null ? this._pixels : null;

  /// <summary>The metafile, where the object is one that can be played.</summary>
  public byte[]? Metafile { get; private init; }

  public static EmfPlusImage Read(ref EmfCursor data) {
    data.Skip(4);
    var type = data.U32();
    if (type == 1) {
      var (width, height, stride, format, kind) = (data.I32(), data.I32(), data.I32(), data.U32(), data.U32());
      return new() {
        _pixels = kind switch {
          0 => EmfBitmaps.Pixels(data.Rest(), width, height, stride, format),
          1 => EmfBitmaps.Compressed(data.Rest()),
          _ => throw new InvalidDataException($"A picture in the metafile is stored in way {kind}, which does not exist.")
        }
      };
    }

    if (type != 2)
      throw new InvalidDataException($"A picture in the metafile is of kind {type}, which does not exist.");

    var form = data.U32();
    var bytes = data.Bytes(Math.Min(data.I32(), data.Remaining)).ToArray();
    return form switch {
      1 or 2 => new() { _pixels = EmfBitmaps.Windows(bytes) },
      3 or 4 or 5 => new() { Metafile = bytes },
      _ => throw new InvalidDataException($"A metafile in the metafile is of kind {form}, which does not exist.")
    };
  }

  /// <summary>The picture as pixels, for which a metafile is played at its own size.</summary>
  public RawImage ToPixels(EmfSurface surface) => this._pixels ??= EmfPlayer.Render(this.Metafile!, surface);
}

/// <summary>What happens where a picture ends before the area it is drawn on.</summary>
internal sealed record EmfPlusImageAttributes(EmfWrapMode Wrap, Rgba32 Beyond) {
  public static EmfPlusImageAttributes Read(ref EmfCursor data) {
    data.Skip(8);
    var wrap = data.U32();
    return new(wrap <= 4 ? (EmfWrapMode)wrap : EmfWrapMode.Clamp, data.Argb());
  }
}

/// <summary>A pen object: the line, the brush it is painted with, and what its width is measured in.</summary>
internal sealed record EmfPlusPen(EmfPen Line, EmfPlusBrush Brush, Matrix2D Transform, EmfPlusUnit Unit) {

  public static EmfPlusPen Read(ref EmfCursor data) {
    data.Skip(8);
    var flags = data.U32();
    var unit = (EmfPlusUnit)data.U32();
    var width = data.F32();
    var transform = Has(0x1) ? data.Matrix() : Matrix2D.Identity;
    var start = Has(0x2) ? (EmfLineCap)data.I32() : EmfLineCap.Flat;
    var end = Has(0x4) ? (EmfLineCap)data.I32() : EmfLineCap.Flat;
    var join = Has(0x8) ? (EmfLineJoin)data.I32() : EmfLineJoin.Miter;
    var miter = Has(0x10) ? data.F32() : 10;
    var style = Has(0x20) ? data.I32() : 0;
    var dashCap = Has(0x40) ? (EmfLineCap)data.I32() : EmfLineCap.Flat;
    var offset = Has(0x80) ? data.F32() : 0;
    var dashes = Has(0x100) ? _Numbers(ref data) : style switch { 1 => [3, 1], 2 => [1, 1], 3 => [3, 1, 1, 1], 4 => [3, 1, 1, 1, 1, 1], _ => [] };
    var alignment = Has(0x200) ? data.I32() : 0;
    var stripes = Has(0x400) ? _Numbers(ref data) : [];
    var customStart = Has(0x800) ? _Cap(ref data) : null;
    var customEnd = Has(0x1000) ? _Cap(ref data) : null;
    return new(new() {
      Width = Math.Abs(width),
      StartCap = customStart != null ? EmfLineCap.Custom : start,
      EndCap = customEnd != null ? EmfLineCap.Custom : end,
      CustomStart = customStart,
      CustomEnd = customEnd,
      DashCap = dashCap,
      Join = join,
      MiterLimit = Math.Max(1, miter),
      Dashes = dashes,
      DashOffset = offset,
      Stripes = stripes,
      IsInset = alignment == 1
    }, EmfPlusBrush.Read(ref data), transform, unit);

    bool Has(uint flag) => (flags & flag) != 0;
  }

  private static double[] _Numbers(ref EmfCursor data) {
    var numbers = new double[data.Count(4)];
    for (var i = 0; i < numbers.Length; ++i)
      numbers[i] = data.F32();
    return numbers;
  }

  private static EmfCustomCap _Cap(ref EmfCursor outer) {
    var data = new EmfCursor(outer.Bytes(outer.I32()));
    return ReadCap(ref data);
  }

  /// <summary>Reads a drawn end of a line, which is also an object of its own.</summary>
  public static EmfCustomCap ReadCap(ref EmfCursor data) {
    data.Skip(4);
    var type = data.U32();
    if (type == 1) {
      var (width, height, inset) = (data.F32(), data.F32(), data.F32());
      var filled = data.U32() != 0;
      var (start, end, join, miter, scale) = ((EmfLineCap)data.I32(), (EmfLineCap)data.I32(), (EmfLineJoin)data.I32(), data.F32(), data.F32());
      var arrow = new EmfPath();
      arrow.AddPolygon(filled ? [(width / 2, -height), (0, 0), (-width / 2, -height), (0, inset - height)] : [(width / 2, -height), (0, 0), (-width / 2, -height)], filled);
      return new(arrow, filled, width == 0 || !filled ? 0 : height / width, scale, start, end, join, miter);
    }

    if (type != 0)
      throw new InvalidDataException($"The end of a line is of kind {type}, which does not exist.");

    var flags = data.U32();
    data.Skip(4);
    var baseInset = data.F32();
    var (first, last, corner, limit, widthScale) = ((EmfLineCap)data.I32(), (EmfLineCap)data.I32(), (EmfLineJoin)data.I32(), data.F32(), data.F32());
    data.Skip(16);
    var shape = new EmfPath();
    if ((flags & 3) != 0) {
      var part = new EmfCursor(data.Bytes(data.I32()));
      shape = EmfPlusPath.Read(ref part).ToPath();
    }

    return new(shape, (flags & 1) != 0, baseInset, widthScale, first, last, corner, limit);
  }
}

/// <summary>What lengths are measured in.</summary>
internal enum EmfPlusUnit { World = 0, Display = 1, Pixel = 2, Point = 3, Inch = 4, Document = 5, Millimeter = 6 }

/// <summary>A font object.</summary>
internal sealed record EmfPlusFont(double Size, EmfPlusUnit Unit, uint Style, string Family) {
  public static EmfPlusFont Read(ref EmfCursor data) {
    data.Skip(4);
    var (size, unit, style) = (data.F32(), (EmfPlusUnit)data.U32(), data.U32());
    data.Skip(4);
    return new(size, unit, style, data.Text(data.I32()).TrimEnd('\0'));
  }

  public bool IsUnderlined => (this.Style & 4) != 0;
  public bool IsStruckOut => (this.Style & 8) != 0;
  public EmfFace Face(EmfFaces faces) => faces.Find(this.Family, (this.Style & 1) != 0, (this.Style & 2) != 0);
}

/// <summary>A region object: areas joined by a tree of operations.</summary>
internal abstract class EmfPlusRegion {

  /// <summary>How deep the tree may be; the reader walks it by calling itself.</summary>
  private const int _MaximumDepth = 256;

  /// <summary>The region on the surface, where none at all stands for everything.</summary>
  public abstract VectorMask? ToMask(EmfSurface surface, Matrix2D world);

  public static EmfPlusRegion Read(ref EmfCursor data) {
    data.Skip(8);
    return _Read(ref data, 0);
  }

  private static EmfPlusRegion _Read(ref EmfCursor data, int depth) {
    if (depth > _MaximumDepth)
      throw new InvalidDataException("A region is nested too deeply.");

    var type = data.U32();
    switch (type) {
      case >= 1 and <= 5:
        var left = _Read(ref data, depth + 1);
        return new Joined(left, _Read(ref data, depth + 1), (EmfCombineMode)type);
      case 0x10000000: {
        var path = new EmfPath();
        path.AddRectangle(data.F32(), data.F32(), data.F32(), data.F32());
        return new Area(path);
      }
      case 0x10000001: {
        var part = new EmfCursor(data.Bytes(data.I32()));
        return new Area(EmfPlusPath.Read(ref part).ToPath());
      }
      case 0x10000002:
        return new Area(new());
      case 0x10000003:
        return new Everything();
      default:
        throw new InvalidDataException($"A region has a part of kind 0x{type:X}, which does not exist.");
    }
  }

  private sealed class Area(EmfPath path) : EmfPlusRegion {
    public override VectorMask ToMask(EmfSurface surface, Matrix2D world) => surface.MaskOf(path.Flatten(world), FillRule.EvenOdd);
  }

  private sealed class Everything : EmfPlusRegion {
    public override VectorMask? ToMask(EmfSurface surface, Matrix2D world) => null;
  }

  private sealed class Joined(EmfPlusRegion left, EmfPlusRegion right, EmfCombineMode mode) : EmfPlusRegion {
    public override VectorMask? ToMask(EmfSurface surface, Matrix2D world) => surface.Combine(left.ToMask(surface, world), right.ToMask(surface, world), mode);
  }
}
