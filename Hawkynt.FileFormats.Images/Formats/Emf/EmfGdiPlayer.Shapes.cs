using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

internal sealed partial class EmfGdiPlayer {

  private void _Draw(uint type, ref EmfCursor data, ReadOnlySpan<byte> record) {
    switch (type) {
      case EmfRecord.MoveToEx: {
        var point = data.Point();
        this._state = this._state with { Current = point };
        if (this._isRecording)
          this._path!.MoveTo(this._Map.Apply(point.X, point.Y));
        break;
      }
      case EmfRecord.LineTo: {
        var path = this._Continued();
        path.LineTo(data.Point());
        this._Show(path, false, true, true);
        break;
      }

      case EmfRecord.PolyLine:
      case EmfRecord.PolyLine16:
      case EmfRecord.Polygon:
      case EmfRecord.Polygon16: {
        data.Skip(16);
        var isClosed = type is EmfRecord.Polygon or EmfRecord.Polygon16;
        var path = new EmfPath();
        path.AddPolygon(_Points(ref data, data.U32(), type is EmfRecord.PolyLine16 or EmfRecord.Polygon16), isClosed);
        this._Show(path, isClosed, true, false);
        break;
      }
      case EmfRecord.PolyLineTo:
      case EmfRecord.PolyLineTo16: {
        data.Skip(16);
        var path = this._Continued();
        foreach (var point in _Points(ref data, data.U32(), type == EmfRecord.PolyLineTo16))
          path.LineTo(point);
        this._Show(path, false, true, true);
        break;
      }
      case EmfRecord.PolyBezier:
      case EmfRecord.PolyBezier16:
      case EmfRecord.PolyBezierTo:
      case EmfRecord.PolyBezierTo16: {
        data.Skip(16);
        var points = _Points(ref data, data.U32(), type is EmfRecord.PolyBezier16 or EmfRecord.PolyBezierTo16);
        var goesOn = type is EmfRecord.PolyBezierTo or EmfRecord.PolyBezierTo16;
        var path = goesOn ? this._Continued() : new();
        var first = goesOn ? 0 : 1;
        if (!goesOn && points.Length > 0)
          path.MoveTo(points[0]);
        for (var i = first; i + 2 < points.Length; i += 3)
          path.CurveTo(points[i], points[i + 1], points[i + 2]);
        this._Show(path, false, true, goesOn);
        break;
      }

      case EmfRecord.PolyPolyLine:
      case EmfRecord.PolyPolyLine16:
      case EmfRecord.PolyPolygon:
      case EmfRecord.PolyPolygon16: {
        data.Skip(16);
        var small = type is EmfRecord.PolyPolyLine16 or EmfRecord.PolyPolygon16;
        var isClosed = type is EmfRecord.PolyPolygon or EmfRecord.PolyPolygon16;
        var figures = data.U32();
        data.Skip(4);
        if (figures > (uint)(data.Remaining / 4))
          throw new InvalidDataException($"A metafile record announces {figures} figures and is too short for them.");

        var counts = new uint[figures];
        for (var i = 0; i < counts.Length; ++i)
          counts[i] = data.U32();

        var path = new EmfPath();
        foreach (var count in counts)
          path.AddPolygon(_Points(ref data, count, small), isClosed);
        this._Show(path, isClosed, true, false);
        break;
      }

      case EmfRecord.PolyDraw:
      case EmfRecord.PolyDraw16:
        this._PolyDraw(ref data, type == EmfRecord.PolyDraw16);
        break;

      case EmfRecord.Rectangle:
        this._Show(_Box(ref data), true, true, false);
        break;
      case EmfRecord.RoundRect: {
        var (x, y, width, height) = _Sides(ref data);
        var (cornerWidth, cornerHeight) = data.Point();
        var path = new EmfPath();
        path.AddRoundRectangle(x, y, width, height, Math.Abs(cornerWidth), Math.Abs(cornerHeight));
        this._Show(path, true, true, false);
        break;
      }
      case EmfRecord.Ellipse: {
        var (x, y, width, height) = _Sides(ref data);
        var path = new EmfPath();
        path.AddEllipse(x, y, width, height);
        this._Show(path, true, true, false);
        break;
      }
      case EmfRecord.Arc:
      case EmfRecord.ArcTo:
      case EmfRecord.Chord:
      case EmfRecord.Pie:
        this._Arc(ref data, type);
        break;
      case EmfRecord.AngleArc: {
        var (x, y) = data.Point();
        var radius = (double)data.U32();
        var (start, sweep) = (-data.F32() * Math.PI / 180, -Math.Clamp(data.F32(), -3600, 3600) * Math.PI / 180);
        var path = this._Continued();
        path.AddArc(x - radius, y - radius, 2 * radius, 2 * radius, start, sweep, false);
        this._Show(path, false, true, true);
        break;
      }
      case EmfRecord.SetPixelV: {
        var (x, y) = data.Point();
        (x, y) = this._state.World.Then(this._PageToDevice).Apply(x, y);
        var path = new VectorPath();
        var ((left, top), (right, bottom)) = (this._toSurface.Apply(Math.Floor(x + 0.5), Math.Floor(y + 0.5)), this._toSurface.Apply(Math.Floor(x + 0.5) + 1, Math.Floor(y + 0.5) + 1));
        path.AddRectangle(left, top, right - left, bottom - top);
        this._Paint(path, FillRule.NonZero, VectorPaint.Solid(data.ColorRef()));
        break;
      }

      case EmfRecord.BeginPath:
        (this._path, this._isRecording) = (new(), true);
        break;
      case EmfRecord.EndPath:
        this._isRecording = false;
        break;
      case EmfRecord.AbortPath:
        (this._path, this._isRecording) = (null, false);
        break;
      case EmfRecord.CloseFigure:
        if (this._isRecording)
          this._path!.Close();
        break;
      case EmfRecord.FillPath:
      case EmfRecord.StrokePath:
      case EmfRecord.StrokeAndFillPath:
        if (this._path is { } finished) {
          this._isRecording = false;
          this._path = null;
          this._Render(type == EmfRecord.StrokePath ? finished : finished.AllClosed(), type != EmfRecord.StrokePath, type != EmfRecord.FillPath);
        }
        break;
      case EmfRecord.WidenPath:
        if (this._path is { } widened)
          this._path = _Lines(this._Outline(widened));
        break;

      case EmfRecord.FillRgn:
      case EmfRecord.PaintRgn:
      case EmfRecord.InvertRgn: {
        data.Skip(16);
        var size = data.I32();
        var brush = type == EmfRecord.FillRgn ? this._BrushOf(data.U32()) : this._state.Brush;
        var area = _Region(data.Bytes(size)).Flatten(this._Map);
        if (type == EmfRecord.InvertRgn)
          this._Paint(area, FillRule.NonZero, new EmfRasterPaint(0x55, null, null));
        else if (this._PaintOf(brush) is { } paint)
          this._Paint(area, FillRule.NonZero, paint);
        break;
      }
      case EmfRecord.FrameRgn: {
        data.Skip(16);
        var size = data.I32();
        var brush = this._BrushOf(data.U32());
        var (width, height) = data.Point();
        var region = _Region(data.Bytes(size));
        if (this._PaintOf(brush) is { } paint)
          this._Paint(this._Frame(region, width, height), FillRule.NonZero, paint, this._surface.MaskOf(region.Flatten(this._Map), FillRule.NonZero));
        break;
      }
      case EmfRecord.ExtFloodFill:
        throw new NotSupportedException("The metafile floods an area up to a colour, which is not supported.");

      default:
        this._DrawTextOrRaster(type, ref data, record);
        break;
    }
  }

  private static (double X, double Y)[] _Points(ref EmfCursor data, uint count, bool small) {
    if (count > (uint)(data.Remaining / (small ? 4 : 8)))
      throw new InvalidDataException($"A metafile record announces {count} points and is too short for them.");

    var points = new (double, double)[count];
    for (var i = 0; i < points.Length; ++i)
      points[i] = data.Point(small);
    return points;
  }

  /// <summary>Reads two corners and puts them in order.</summary>
  private static (double X, double Y, double Width, double Height) _Sides(ref EmfCursor data) {
    var ((left, top), (right, bottom)) = (data.Point(), data.Point());
    return (Math.Min(left, right), Math.Min(top, bottom), Math.Abs(right - left), Math.Abs(bottom - top));
  }

  /// <summary>A path that starts where the last line ended.</summary>
  private EmfPath _Continued() {
    var path = new EmfPath();
    path.MoveTo(this._state.Current);
    return path;
  }

  private void _PolyDraw(ref EmfCursor data, bool small) {
    data.Skip(16);
    var points = _Points(ref data, data.U32(), small);
    var kinds = data.Bytes(points.Length);
    var path = this._Continued();
    for (var i = 0; i < points.Length; ++i) {
      switch (kinds[i] & 6) {
        case 6:
          path.MoveTo(points[i]);
          break;
        case 2:
          path.LineTo(points[i]);
          break;
        case 4 when i + 2 < points.Length:
          path.CurveTo(points[i], points[i + 1], points[i + 2]);
          i += 2;
          break;
        default:
          throw new InvalidDataException($"The metafile draws to a point of kind {kinds[i]}, which does not exist.");
      }

      if ((kinds[i] & 1) != 0)
        path.Close();
    }

    this._Show(path, false, true, true);
  }

  private void _Arc(ref EmfCursor data, uint type) {
    var (x, y, width, height) = _Sides(ref data);
    var (from, to) = (data.Point(), data.Point());
    var (centreX, centreY) = (x + width / 2, y + height / 2);
    var (start, end) = (AngleOf(from), AngleOf(to));

    // Turning against the clock is meant as it is seen, so a mapping that turns the page over turns this over.
    var isPositive = this._state.IsClockwise == this._PageToDevice.Then(this._state.World).Determinant > 0;
    var sweep = end - start;
    if (isPositive && sweep <= 0)
      sweep += 2 * Math.PI;
    else if (!isPositive && sweep >= 0)
      sweep -= 2 * Math.PI;

    var goesOn = type == EmfRecord.ArcTo;
    var path = goesOn ? this._Continued() : new();
    if (type == EmfRecord.Pie)
      path.MoveTo((centreX, centreY));
    path.AddArc(x, y, width, height, start, sweep, type is EmfRecord.Arc or EmfRecord.Chord);
    var isArea = type is EmfRecord.Chord or EmfRecord.Pie;
    if (isArea)
      path.Close();
    this._Show(path, isArea, true, goesOn);
    return;

    double AngleOf((double X, double Y) point) => Math.Atan2((point.Y - centreY) * width, (point.X - centreX) * height);
  }

  // ---------------------------------------------------------------------------------------------
  // painting
  // ---------------------------------------------------------------------------------------------

  /// <summary>Draws a shape, or adds it to the path being recorded.</summary>
  private void _Show(EmfPath shape, bool fills, bool strokes, bool moves) {
    if (moves)
      this._state = this._state with { Current = shape.Current };

    if (!this._isRecording) {
      var onSurface = new EmfPath();
      onSurface.Append(shape, this._Map);
      this._Render(onSurface, fills, strokes);
      return;
    }

    // What goes on from the last point is one figure with what came before it.
    if (moves && !this._path!.IsEmpty)
      this._path.Continue(shape, this._Map);
    else
      this._path!.Append(shape, this._Map);
  }

  private void _Render(EmfPath path, bool fills, bool strokes) {
    if (fills && this._PaintOf(this._state.Brush) is { } fill)
      this._Paint(path.Flatten(Matrix2D.Identity), this._FillRule, fill);
    if (!strokes || this._PaintOf(this._state.Pen.Brush) is not { } line)
      return;

    var pen = this._state.Pen;
    var clip = pen.Line.IsInset ? this._surface.MaskOf(path.Flatten(Matrix2D.Identity), FillRule.EvenOdd) : null;
    if (pen.FillsGaps && this._state.IsOpaque)
      this._Paint(this._Outline(path, pen.Line with { Dashes = [] }), FillRule.NonZero, this._WithMode(VectorPaint.Solid(this._state.BackColour)));
    this._Paint(this._Outline(path), FillRule.NonZero, line, clip);
  }

  private VectorPath _Outline(EmfPath path, EmfPen? line = null) {
    var pen = this._state.Pen;
    var (x, y) = this._toSurface.ApplyVector(0.5, 0.5);
    return EmfStroke.Outline(path, (line ?? pen.Line) with { MiterLimit = this._state.MiterLimit }, Matrix2D.Translation(x, y), pen.IsCosmetic ? this._toSurface : this._Map);
  }

  /// <summary>A line of the given breadth along the edge of a region; what lies outside is cut off.</summary>
  private VectorPath _Frame(EmfPath region, double width, double height)
    => EmfStroke.Outline(region, new() { Width = 2 }, this._Map, Matrix2D.Scaling(Math.Max(1, Math.Abs(width)), Math.Max(1, Math.Abs(height))).Then(this._Map));

  private static EmfPath _Lines(VectorPath path) {
    var result = new EmfPath();
    foreach (var (xs, ys, _) in path.SubPaths) {
      var points = new (double, double)[xs.Length];
      for (var i = 0; i < points.Length; ++i)
        points[i] = (xs.Span[i], ys.Span[i]);
      result.AddPolygon(points);
    }

    return result;
  }

  private void _Paint(VectorPath area, FillRule rule, VectorPaint paint, VectorMask? within = null) {
    this.HasDrawn = true;
    this._surface.Fill(area, rule, paint, within == null ? this._Clip : this._surface.Combine(this._Clip, within, EmfCombineMode.Intersect));
  }

  private EmfGdiBrush _BrushOf(uint number)
    => ((number & _StockObject) != 0 ? _Stock(number & ~_StockObject) : this._objects.GetValueOrDefault(number)) as EmfGdiBrush ?? EmfGdiBrush.None;

  /// <summary>The paint a brush makes, or nothing where it paints nothing.</summary>
  private VectorPaint? _PaintOf(EmfGdiBrush brush) => this._PlainPaintOf(brush) is { } paint ? this._WithMode(paint) : null;

  private VectorPaint _WithMode(VectorPaint paint) => this._state.Rop2 == 13 ? paint : new EmfRasterPaint(EmfRasterPaint.OfMode(this._state.Rop2), paint, null);

  private VectorPaint? _PlainPaintOf(EmfGdiBrush brush) {
    if (brush.IsNone)
      return null;

    var origin = this._state.BrushOrigin;
    if (brush.Hatch is { } hatch) {
      var ((x, y), (left, top)) = (this._toSurface.Apply(origin.X, origin.Y), this._toSurface.Apply(0, 0));
      return new EmfHatchPaint(hatch, brush.Colour, this._state.IsOpaque ? this._state.BackColour : default, (int)Math.Round(x - left), (int)Math.Round(y - top));
    }

    if (brush.Tile is not { } tile)
      return VectorPaint.Solid(brush.Colour);

    if (brush.IsTwoColour)
      tile = _Recoloured(tile, this._state.TextColour, this._state.BackColour);
    return Matrix2D.Translation(origin.X, origin.Y).Then(this._toSurface).Inverse is { } inverse
      ? new EmfImagePaint(tile, inverse, EmfWrapMode.Tile, null, true)
      : null;
  }

  private static RawImage _Recoloured(RawImage tile, Rgba32 dark, Rgba32 light) {
    var pixels = new byte[tile.PixelData.Length];
    for (var i = 0; i < pixels.Length; i += 4) {
      var colour = tile.PixelData[i] >= 128 ? light : dark;
      (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.R, colour.G, colour.B, 255);
    }

    return new() { Width = tile.Width, Height = tile.Height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }
}
