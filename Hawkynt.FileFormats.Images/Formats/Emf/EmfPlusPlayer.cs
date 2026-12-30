using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>The numbers of the EMF+ records.</summary>
internal static class EmfPlusRecord {
  public const ushort
    Header = 0x4001, EndOfFile = 0x4002, Comment = 0x4003, GetDC = 0x4004,
    Object = 0x4008, Clear = 0x4009, FillRects = 0x400A, DrawRects = 0x400B, FillPolygon = 0x400C, DrawLines = 0x400D,
    FillEllipse = 0x400E, DrawEllipse = 0x400F, FillPie = 0x4010, DrawPie = 0x4011, DrawArc = 0x4012, FillRegion = 0x4013,
    FillPath = 0x4014, DrawPath = 0x4015, FillClosedCurve = 0x4016, DrawClosedCurve = 0x4017, DrawCurve = 0x4018,
    DrawBeziers = 0x4019, DrawImage = 0x401A, DrawImagePoints = 0x401B, DrawString = 0x401C, SetRenderingOrigin = 0x401D,
    SetInterpolationMode = 0x4021, SetPixelOffsetMode = 0x4022, SetCompositingMode = 0x4023, Save = 0x4025, Restore = 0x4026, BeginContainer = 0x4027,
    BeginContainerNoParams = 0x4028, EndContainer = 0x4029, SetWorldTransform = 0x402A, ResetWorldTransform = 0x402B,
    MultiplyWorldTransform = 0x402C, TranslateWorldTransform = 0x402D, ScaleWorldTransform = 0x402E,
    RotateWorldTransform = 0x402F, SetPageTransform = 0x4030, ResetClip = 0x4031, SetClipRect = 0x4032, SetClipPath = 0x4033,
    SetClipRegion = 0x4034, OffsetClip = 0x4035, DrawDriverString = 0x4036, SerializableObject = 0x4038;
}

/// <summary>Plays EMF+ records.</summary>
/// <remarks>
/// Smoothing, contrast and quality settings are passed over: everything is drawn smoothed. So are
/// the records of the terminal server and those for printers in several versions, which no writer
/// puts into files.
/// </remarks>
internal sealed class EmfPlusPlayer {

  /// <summary>What a save keeps.</summary>
  /// <param name="Outer">From the coordinates a container is drawn in to the surface.</param>
  /// <param name="World">The transform the drawing sets.</param>
  /// <param name="Unit">What the page is measured in.</param>
  /// <param name="PageScale">What the page is multiplied by on top.</param>
  /// <param name="Base">The clip area of what the container lies in.</param>
  /// <param name="Clip">The clip area set since.</param>
  /// <param name="Origin">Where patterns of pixels begin.</param>
  /// <param name="IsNearest">Whether enlarged pictures keep the edges of their pixels.</param>
  /// <param name="IsCopying">Whether transparent colours replace what is below.</param>
  /// <param name="IsExact">Whether whole coordinates mean the edges of pixels to lines too, not their middles.</param>
  private sealed record _State(Matrix2D Outer, Matrix2D World, EmfPlusUnit Unit, double PageScale, VectorMask? Base, VectorMask? Clip, (int X, int Y) Origin, bool IsNearest, bool IsCopying, bool IsExact);

  private const int _MaximumStates = 4096;

  private readonly EmfSurface _surface;
  private readonly Matrix2D _toSurface;
  private readonly int _depth;
  private readonly object?[] _objects = new object?[256];
  private readonly List<(uint Id, bool IsContainer, _State State)> _saved = [];
  private _State _state;
  private (double X, double Y) _dpi;
  private bool _isPrinter;
  private VectorMask? _clip;
  private bool _clipIsKnown;

  /// <summary>The parts of an object that is spread over several records, and what it comes to in all.</summary>
  private MemoryStream? _parts;
  private uint _partsTotal;
  private int _partsFlags;

  public EmfPlusPlayer(EmfSurface surface, EmfFrame frame, Matrix2D toSurface, VectorMask? clip, int depth) {
    (this._surface, this._toSurface, this._depth) = (surface, toSurface, depth);
    this._dpi = (frame.DpiX, frame.DpiY);
    this._state = new(toSurface, Matrix2D.Identity, EmfPlusUnit.Display, 1, clip, null, default, false, false, false);
  }

  /// <summary>Whether anything was drawn.</summary>
  public bool HasDrawn { get; private set; }

  /// <summary>The area drawing is confined to at the moment.</summary>
  public VectorMask? Clip {
    get {
      if (!this._clipIsKnown)
        (this._clip, this._clipIsKnown) = (this._surface.Combine(this._state.Base, this._state.Clip, EmfCombineMode.Intersect), true);
      return this._clip;
    }
  }

  /// <summary>From what the page is measured in to the surface.</summary>
  private Matrix2D _PageToSurface => Matrix2D.Scaling(
    this._Pixels(this._state.Unit, this._dpi.X) * this._state.PageScale,
    this._Pixels(this._state.Unit, this._dpi.Y) * this._state.PageScale
  ).Then(this._state.Outer);

  private Matrix2D _World => this._state.World.Then(this._PageToSurface);

  /// <summary>How many pixels a unit has.</summary>
  private double _Pixels(EmfPlusUnit unit, double dpi) => unit switch {
    EmfPlusUnit.World or EmfPlusUnit.Pixel => 1,
    EmfPlusUnit.Display => this._isPrinter ? dpi / 100 : 1,
    EmfPlusUnit.Point => dpi / 72,
    EmfPlusUnit.Inch => dpi,
    EmfPlusUnit.Document => dpi / 300,
    EmfPlusUnit.Millimeter => dpi / 25.4,
    _ => throw new InvalidDataException($"The metafile measures in unit {(int)unit}, which does not exist.")
  };

  public void Play(ushort type, ushort flags, ReadOnlySpan<byte> record) {
    this._surface.CountRecord();
    var data = new EmfCursor(record);
    if (type != EmfPlusRecord.Object && this._parts != null)
      this._FinishParts();

    var small = (flags & 0x4000) != 0;
    switch (type) {
      case EmfPlusRecord.Header:
        data.Skip(4);
        this._isPrinter = (data.U32() & 1) == 0;
        var (dpiX, dpiY) = (data.U32(), data.U32());
        this._dpi = (dpiX is > 0 and < 100_000 ? dpiX : this._dpi.X, dpiY is > 0 and < 100_000 ? dpiY : this._dpi.Y);
        break;

      case EmfPlusRecord.Object:
        this._Object(flags, record);
        break;

      case EmfPlusRecord.Clear: {
        var everywhere = new VectorPath();
        everywhere.AddRectangle(0, 0, this._surface.Width, this._surface.Height);
        this.HasDrawn = true;
        this._surface.Fill(everywhere, FillRule.NonZero, new EmfCopyPaint(VectorPaint.Solid(data.Argb())), this.Clip);
        break;
      }

      case EmfPlusRecord.FillRects: {
        var brush = this._Brush(ref data, flags);
        var path = new EmfPath();
        foreach (var (x, y, width, height) in _Rects(ref data, small))
          if (width > 0 && height > 0)
            path.AddRectangle(x, y, width, height);
        this._Fill(path, FillRule.NonZero, brush);
        break;
      }
      case EmfPlusRecord.DrawRects: {
        var path = new EmfPath();
        foreach (var (x, y, width, height) in _Rects(ref data, small))
          path.AddRectangle(x, y, width, height);
        this._Draw(path, flags);
        break;
      }

      case EmfPlusRecord.FillPolygon: {
        var brush = this._Brush(ref data, flags);
        this._Fill(_Polygon(_Points(ref data, flags), true), FillRule.EvenOdd, brush);
        break;
      }
      case EmfPlusRecord.DrawLines:
        this._Draw(_Polygon(_Points(ref data, flags), (flags & 0x2000) != 0), flags);
        break;

      case EmfPlusRecord.FillEllipse: {
        var brush = this._Brush(ref data, flags);
        this._Fill(_Round(_Rect(ref data, small)), FillRule.EvenOdd, brush);
        break;
      }
      case EmfPlusRecord.DrawEllipse:
        this._Draw(_Round(_Rect(ref data, small)), flags);
        break;

      case EmfPlusRecord.FillPie: {
        var brush = this._Brush(ref data, flags);
        this._Fill(_Arc(ref data, small, true), FillRule.EvenOdd, brush);
        break;
      }
      case EmfPlusRecord.DrawPie:
        this._Draw(_Arc(ref data, small, true), flags);
        break;
      case EmfPlusRecord.DrawArc:
        this._Draw(_Arc(ref data, small, false), flags);
        break;

      case EmfPlusRecord.FillRegion: {
        var brush = this._Brush(ref data, flags);
        if (brush == null || this._Get<EmfPlusRegion>(flags) is not { } region)
          break;

        var everywhere = new VectorPath();
        everywhere.AddRectangle(0, 0, this._surface.Width, this._surface.Height);
        this._Paint(everywhere, FillRule.NonZero, brush, this._surface.Combine(this.Clip, region.ToMask(this._surface, this._World), EmfCombineMode.Intersect));
        break;
      }

      case EmfPlusRecord.FillPath:
        this._Fill(this._Get<EmfPlusPath>(flags)?.ToPath() ?? new(), FillRule.EvenOdd, this._Brush(ref data, flags));
        break;
      case EmfPlusRecord.DrawPath:
        this._Draw(this._Get<EmfPlusPath>(flags)?.ToPath() ?? new(), data.I32());
        break;

      case EmfPlusRecord.FillClosedCurve: {
        var brush = this._Brush(ref data, flags);
        var tension = data.F32();
        this._Fill(_Spline(_Points(ref data, flags), tension, true), (flags & 0x2000) != 0 ? FillRule.NonZero : FillRule.EvenOdd, brush);
        break;
      }
      case EmfPlusRecord.DrawClosedCurve: {
        var tension = data.F32();
        this._Draw(_Spline(_Points(ref data, flags), tension, true), flags);
        break;
      }
      case EmfPlusRecord.DrawCurve: {
        var tension = data.F32();
        var (first, count) = (data.I32(), data.I32());
        var points = _Points(ref data, flags);
        if (first < 0 || count < 0 || (long)first + count >= points.Length && count > 0)
          throw new InvalidDataException($"A curve of {points.Length} points is to be drawn from point {first} over {count} pieces.");

        var path = new EmfPath();
        path.AddSpline(points, tension, false, first, count);
        this._Draw(path, flags);
        break;
      }
      case EmfPlusRecord.DrawBeziers: {
        var points = _Points(ref data, flags);
        var path = new EmfPath();
        if (points.Length > 0)
          path.MoveTo(points[0]);
        for (var i = 1; i + 2 < points.Length; i += 3)
          path.CurveTo(points[i], points[i + 1], points[i + 2]);
        this._Draw(path, flags);
        break;
      }

      case EmfPlusRecord.DrawImage:
      case EmfPlusRecord.DrawImagePoints:
        this._Image(ref data, type, flags);
        break;

      case EmfPlusRecord.DrawString:
        this._String(ref data, flags);
        break;
      case EmfPlusRecord.DrawDriverString:
        this._Glyphs(ref data, flags);
        break;

      case EmfPlusRecord.SetRenderingOrigin:
        this._state = this._state with { Origin = (data.I32(), data.I32()) };
        break;
      case EmfPlusRecord.SetInterpolationMode:
        this._state = this._state with { IsNearest = (flags & 0xFF) == 5 };
        break;
      case EmfPlusRecord.SetPixelOffsetMode:
        this._state = this._state with { IsExact = (flags & 0xFF) is 2 or 4 };
        break;
      case EmfPlusRecord.SetCompositingMode:
        this._state = this._state with { IsCopying = (flags & 0xFF) == 1 };
        break;

      case EmfPlusRecord.Save:
        this._Save(data.U32(), false);
        break;
      case EmfPlusRecord.BeginContainer: {
        var target = _Rect(ref data, false);
        var source = _Rect(ref data, false);
        this._Save(data.U32(), true);
        var unit = (EmfPlusUnit)(flags & 0xFF);
        var (scaleX, scaleY) = (this._Pixels(unit, this._dpi.X), this._Pixels(unit, this._dpi.Y));
        if (source.Width == 0 || source.Height == 0)
          throw new InvalidDataException("A container of the metafile is mapped from an area without a size.");

        this._Enter(Matrix2D.Translation(-source.X * scaleX, -source.Y * scaleY)
          .Then(Matrix2D.Scaling(target.Width / (source.Width * scaleX), target.Height / (source.Height * scaleY)))
          .Then(Matrix2D.Translation(target.X, target.Y)));
        break;
      }
      case EmfPlusRecord.BeginContainerNoParams:
        this._Save(data.U32(), true);
        this._Enter(Matrix2D.Identity);
        break;
      case EmfPlusRecord.Restore:
        this._Restore(data.U32(), false);
        break;
      case EmfPlusRecord.EndContainer:
        this._Restore(data.U32(), true);
        break;

      case EmfPlusRecord.SetWorldTransform:
        this._state = this._state with { World = data.Matrix() };
        break;
      case EmfPlusRecord.ResetWorldTransform:
        this._state = this._state with { World = Matrix2D.Identity };
        break;
      case EmfPlusRecord.MultiplyWorldTransform:
        this._Multiply(data.Matrix(), flags);
        break;
      case EmfPlusRecord.TranslateWorldTransform:
        this._Multiply(Matrix2D.Translation(data.F32(), data.F32()), flags);
        break;
      case EmfPlusRecord.ScaleWorldTransform:
        this._Multiply(Matrix2D.Scaling(data.F32(), data.F32()), flags);
        break;
      case EmfPlusRecord.RotateWorldTransform:
        this._Multiply(Matrix2D.Rotation(data.F32() * Math.PI / 180), flags);
        break;
      case EmfPlusRecord.SetPageTransform: {
        var unit = (EmfPlusUnit)(flags & 0xFF);
        _ = this._Pixels(unit, 1);
        this._state = this._state with { Unit = unit, PageScale = data.Remaining >= 4 ? data.F32() : 1 };
        break;
      }

      case EmfPlusRecord.ResetClip:
        this._SetClip(null);
        break;
      case EmfPlusRecord.SetClipRect: {
        var (x, y, width, height) = _Rect(ref data, false);
        var path = new EmfPath();
        path.AddRectangle(x, y, width, height);
        this._CombineClip(this._surface.MaskOf(path.Flatten(this._World), FillRule.NonZero), flags);
        break;
      }
      case EmfPlusRecord.SetClipPath:
        if (this._Get<EmfPlusPath>(flags) is { } outline)
          this._CombineClip(this._surface.MaskOf(outline.ToPath().Flatten(this._World), FillRule.EvenOdd), flags);
        break;
      case EmfPlusRecord.SetClipRegion:
        if (this._Get<EmfPlusRegion>(flags) is { } area)
          this._CombineClip(area.ToMask(this._surface, this._World), flags);
        break;
      case EmfPlusRecord.OffsetClip: {
        var (dx, dy) = this._World.ApplyVector(data.F32(), data.F32());
        this._SetClip(this._surface.Move(this._state.Clip, dx, dy));
        break;
      }

      case EmfPlusRecord.SerializableObject:
        throw new NotSupportedException("The metafile draws a picture through a GDI+ effect, which is not supported.");
    }
  }

  // ---------------------------------------------------------------------------------------------
  // objects
  // ---------------------------------------------------------------------------------------------

  private void _Object(ushort flags, ReadOnlySpan<byte> record) {
    var continues = (flags & 0x8000) != 0;
    if (this._parts != null && (flags & 0x7FFF) != this._partsFlags)
      this._FinishParts();

    if (!continues && this._parts == null) {
      this._Store(flags, record);
      return;
    }

    // Every part begins with the size of the whole; the last one may come without the mark and then without the size.
    if (continues) {
      var data = new EmfCursor(record);
      this._partsTotal = data.U32();
      record = data.Rest();
    } else if (record.Length >= 4 && this._partsTotal == this._parts!.Length + record.Length - 4)
      record = record[4..];

    this._parts ??= new();
    this._partsFlags = flags & 0x7FFF;
    this._parts.Write(record);
    if (!continues || this._parts.Length >= this._partsTotal)
      this._FinishParts();
  }

  private void _FinishParts() {
    var parts = this._parts!;
    this._parts = null;
    if (parts.Length < this._partsTotal)
      throw new InvalidDataException($"An object of {this._partsTotal} bytes is spread over records that hold {parts.Length}.");

    this._Store(this._partsFlags, parts.ToArray());
  }

  private void _Store(int flags, ReadOnlySpan<byte> record) {
    var data = new EmfCursor(record);
    var type = flags >> 8 & 0x7F;
    this._objects[flags & 0xFF] = type switch {
      1 => EmfPlusBrush.Read(ref data),
      2 => EmfPlusPen.Read(ref data),
      3 => EmfPlusPath.Read(ref data),
      4 => EmfPlusRegion.Read(ref data),
      5 => EmfPlusImage.Read(ref data),
      6 => EmfPlusFont.Read(ref data),
      7 => EmfStringFormat.Read(ref data),
      8 => EmfPlusImageAttributes.Read(ref data),
      9 => EmfPlusPen.ReadCap(ref data),
      _ => throw new InvalidDataException($"The metafile defines an object of kind {type}, which does not exist.")
    };
  }

  /// <summary>The object of that number, or nothing where the file has not defined one of that kind.</summary>
  /// <remarks>Files that name objects they never defined exist; as in GDI+, only the record that does so is lost.</remarks>
  private T? _Get<T>(int number) where T : class => this._objects[number & 0xFF] as T;

  private EmfPlusBrush? _Brush(ref EmfCursor data, ushort flags) => (flags & 0x8000) != 0 ? new EmfPlusBrush.Solid(data.Argb()) : this._Get<EmfPlusBrush>(data.I32());

  // ---------------------------------------------------------------------------------------------
  // shapes
  // ---------------------------------------------------------------------------------------------

  private static (double X, double Y, double Width, double Height) _Rect(ref EmfCursor data, bool small)
    => small ? (data.I16(), data.I16(), data.I16(), data.I16()) : (data.F32(), data.F32(), data.F32(), data.F32());

  private static (double X, double Y, double Width, double Height)[] _Rects(ref EmfCursor data, bool small) {
    var rects = new (double, double, double, double)[data.Count(small ? 8 : 16)];
    for (var i = 0; i < rects.Length; ++i)
      rects[i] = _Rect(ref data, small);
    return rects;
  }

  private static (double X, double Y)[] _Points(ref EmfCursor data, ushort flags) => EmfPlusPath.ReadPoints(ref data, data.U32(), (flags & 0x800) != 0, (flags & 0x4000) != 0);

  private static EmfPath _Polygon((double X, double Y)[] points, bool closed) {
    var path = new EmfPath();
    path.AddPolygon(points, closed);
    return path;
  }

  private static EmfPath _Spline((double X, double Y)[] points, double tension, bool closed) {
    var path = new EmfPath();
    path.AddSpline(points, tension, closed, 0, closed ? points.Length : points.Length - 1);
    return path;
  }

  private static EmfPath _Round((double X, double Y, double Width, double Height) box) {
    var path = new EmfPath();
    path.AddEllipse(box.X, box.Y, box.Width, box.Height);
    return path;
  }

  private static EmfPath _Arc(ref EmfCursor data, bool small, bool isPie) {
    var (start, sweep) = (data.F32(), Math.Clamp(data.F32(), -360, 360));
    var (x, y, width, height) = _Rect(ref data, small);
    var path = new EmfPath();
    var (from, to) = (_OnEllipse(start, width, height), _OnEllipse(start + sweep, width, height));
    if (!isPie || Math.Abs(sweep) >= 360) {
      path.AddArc(x, y, width, height, from, to - from, true);
      if (isPie)
        path.Close();
      return path;
    }

    path.MoveTo((x + width / 2, y + height / 2));
    path.AddArc(x, y, width, height, from, to - from, false);
    path.Close();
    return path;
  }

  /// <summary>The angle on the circle an ellipse is squeezed from, for the angle a line to the point has.</summary>
  private static double _OnEllipse(double degrees, double width, double height) {
    var turns = Math.Round(degrees / 360);
    var angle = (degrees - turns * 360) * Math.PI / 180;
    return Math.Atan2(Math.Sin(angle) * Math.Abs(width), Math.Cos(angle) * Math.Abs(height)) + turns * 2 * Math.PI;
  }

  // ---------------------------------------------------------------------------------------------
  // drawing
  // ---------------------------------------------------------------------------------------------

  private void _Fill(EmfPath path, FillRule rule, EmfPlusBrush? brush) {
    if (brush != null && !path.IsEmpty)
      this._Paint(path.Flatten(this._World), rule, brush, this.Clip);
  }

  private void _Paint(VectorPath area, FillRule rule, EmfPlusBrush brush, VectorMask? clip) {
    this.HasDrawn = true;
    var (x, y) = this._toSurface.Apply(this._state.Origin.X, this._state.Origin.Y);
    var (left, top) = this._toSurface.Apply(0, 0);
    var paint = brush.Paint(this._surface, this._World, ((int)Math.Round(x - left), (int)Math.Round(y - top)));
    this._surface.Fill(area, rule, this._state.IsCopying ? new EmfCopyPaint(paint) : paint, clip);
  }

  private void _Draw(EmfPath path, int number) {
    if (path.IsEmpty || this._Get<EmfPlusPen>(number) is not { } pen)
      return;

    var world = this._World;
    var nib = pen.Unit switch {
      EmfPlusUnit.World => world,
      EmfPlusUnit.Pixel => this._toSurface,
      _ => Matrix2D.Scaling(this._Pixels(pen.Unit, this._dpi.X), this._Pixels(pen.Unit, this._dpi.Y)).Then(this._state.World).Then(this._state.Outer)
    };
    var clip = pen.Line.IsInset ? this._surface.Combine(this.Clip, this._surface.MaskOf(path.Flatten(world), FillRule.EvenOdd), EmfCombineMode.Intersect) : this.Clip;
    var (x, y) = this._state.IsExact ? default : this._toSurface.ApplyVector(0.5, 0.5);
    this._Paint(EmfStroke.Outline(path, pen.Line, world.Then(Matrix2D.Translation(x, y)), pen.Transform.Then(nib)), FillRule.NonZero, pen.Brush, clip);
  }

  private void _Image(ref EmfCursor data, ushort type, ushort flags) {
    var small = (flags & 0x4000) != 0;
    if (type == EmfPlusRecord.DrawImagePoints && (flags & 0x2000) != 0)
      throw new NotSupportedException("The metafile draws a picture through a GDI+ effect, which is not supported.");

    if (this._Get<EmfPlusImage>(flags) is not { } image)
      return;

    var attributes = this._objects[data.U32() & 0xFF] as EmfPlusImageAttributes;
    data.Skip(4);
    var source = _Rect(ref data, false);
    (double X, double Y) corner, right, below;
    if (type == EmfPlusRecord.DrawImage) {
      var (x, y, width, height) = _Rect(ref data, small);
      (corner, right, below) = ((x, y), (x + width, y), (x, y + height));
    } else {
      var points = _Points(ref data, flags);
      if (points.Length != 3)
        throw new InvalidDataException($"A picture is placed by {points.Length} points instead of three.");
      (corner, right, below) = (points[0], points[1], points[2]);
    }

    if (source.Width == 0 || source.Height == 0)
      return;

    // From the pixels of the picture to the parallelogram, and on to the surface.
    var place = new Matrix2D(
      (right.X - corner.X) / source.Width, (right.Y - corner.Y) / source.Width,
      (below.X - corner.X) / source.Height, (below.Y - corner.Y) / source.Height,
      corner.X, corner.Y
    );
    place = Matrix2D.Translation(-source.X, -source.Y).Then(place).Then(this._World);
    this.HasDrawn = true;

    var area = new EmfPath();
    area.AddRectangle(source.X, source.Y, source.Width, source.Height);
    if (image.Metafile is { } metafile) {
      this._Metafile(metafile, place, area);
      return;
    }

    if (place.Inverse is not { } inverse)
      return;

    var pixels = image.ToPixels(this._surface);
    var wrap = attributes?.Wrap ?? EmfWrapMode.Clamp;
    if (wrap != EmfWrapMode.Clamp) {
      this._surface.Fill(area.Flatten(place), FillRule.NonZero, this._Copying(new EmfImagePaint(pixels, inverse, wrap, null, this._state.IsNearest)), this.Clip);
      return;
    }

    if (attributes is { Beyond.A: > 0 })
      this._surface.Fill(area.Flatten(place), FillRule.NonZero, this._Copying(VectorPaint.Solid(attributes.Beyond)), this.Clip);

    var (x0, x1) = (Math.Max(0, Math.Min(source.X, source.X + source.Width)), Math.Min(pixels.Width, Math.Max(source.X, source.X + source.Width)));
    var (y0, y1) = (Math.Max(0, Math.Min(source.Y, source.Y + source.Height)), Math.Min(pixels.Height, Math.Max(source.Y, source.Y + source.Height)));
    if (x1 <= x0 || y1 <= y0)
      return;

    var part = new EmfPath();
    part.AddRectangle(x0, y0, x1 - x0, y1 - y0);
    this._surface.Fill(part.Flatten(place), FillRule.NonZero, this._Copying(new EmfImagePaint(pixels, inverse, EmfWrapMode.Clamp, (x0, y0, x1 - x0, y1 - y0), this._state.IsNearest)), this.Clip);
  }

  private VectorPaint _Copying(VectorPaint paint) => this._state.IsCopying ? new EmfCopyPaint(paint) : paint;

  /// <summary>Plays a metafile where a picture would go, whose pixels are those of the device it was recorded for.</summary>
  private void _Metafile(byte[] metafile, Matrix2D place, EmfPath area) {
    var clip = this._surface.Combine(this.Clip, this._surface.MaskOf(area.Flatten(place), FillRule.NonZero), EmfCombineMode.Intersect);
    EmfPlayer.Play(metafile, this._surface, place, clip, this._depth + 1);
  }

  // ---------------------------------------------------------------------------------------------
  // text
  // ---------------------------------------------------------------------------------------------

  /// <summary>The size of an em in the coordinates of the drawing.</summary>
  private double _Em(EmfPlusFont font)
    => font.Unit is EmfPlusUnit.World or EmfPlusUnit.Pixel
      ? font.Size
      : font.Size * this._Pixels(font.Unit, this._dpi.Y) / (this._Pixels(this._state.Unit, this._dpi.Y) * (this._state.PageScale == 0 ? 1 : this._state.PageScale));

  private void _String(ref EmfCursor data, ushort flags) {
    var brush = this._Brush(ref data, flags);
    var format = this._objects[data.U32() & 0xFF] as EmfStringFormat ?? new EmfStringFormat();
    var length = data.I32();
    var box = _Rect(ref data, false);
    var text = data.Text(length);
    if (this._Get<EmfPlusFont>(flags) is { } font)
      this._Fill(EmfTextLayout.Set(font.Face(this._surface.Faces), this._Em(font), text, box, format, font.IsUnderlined, font.IsStruckOut), FillRule.NonZero, brush);
  }

  /// <summary>Draws characters or glyphs at places given one by one.</summary>
  private void _Glyphs(ref EmfCursor data, ushort flags) {
    var brush = this._Brush(ref data, flags);
    var options = data.U32();
    var hasMatrix = data.U32() != 0;
    var count = data.Count(2);
    var isText = (options & 1) != 0;
    var isVertical = (options & 2) != 0;
    var isRun = (options & 4) != 0;
    var codes = new int[count];
    for (var i = 0; i < count; ++i)
      codes[i] = data.U16();

    // Only the first place counts in a run; GDI+ leaves the others out, but room for them may have been kept.
    var hasAll = !isRun || data.Remaining - (hasMatrix ? 24 : 0) >= count * 8L;
    var places = EmfPlusPath.ReadPoints(ref data, hasAll ? (uint)count : Math.Min(1u, (uint)count), false, false);
    var turn = hasMatrix ? data.Matrix() : Matrix2D.Identity;
    if (this._Get<EmfPlusFont>(flags) is not { } font)
      return;

    var (face, em) = (font.Face(this._surface.Faces), this._Em(font));
    var path = new EmfPath();
    var (x, y) = places.Length > 0 ? places[0] : default;
    for (var i = 0; i < count; ++i) {
      if (!isRun)
        (x, y) = places[i];

      var place = (isVertical ? new Matrix2D(0, em, -em, 0, 0, 0) : Matrix2D.Scaling(em, em)).Then(Matrix2D.Translation(x, y)).Then(turn);
      if (isText)
        face.Draw(path, codes[i], place);
      else
        face.DrawGlyph(path, codes[i], place);

      var advance = (isText ? face.Advance(codes[i]) : face.GlyphAdvance(codes[i])) * em;
      if (isRun)
        (x, y) = isVertical ? (x, y + advance) : (x + advance, y);
    }

    this._Fill(path, FillRule.NonZero, brush);
  }

  // ---------------------------------------------------------------------------------------------
  // state
  // ---------------------------------------------------------------------------------------------

  private void _Multiply(Matrix2D by, ushort flags) => this._state = this._state with { World = (flags & 0x2000) != 0 ? this._state.World.Then(by) : by.Then(this._state.World) };

  private void _Save(uint id, bool isContainer) {
    if (this._saved.Count >= _MaximumStates)
      throw new InvalidDataException($"The metafile saves its state more than {_MaximumStates} times without restoring it.");

    this._saved.Add((id, isContainer, this._state));
  }

  /// <summary>Begins a container: what is set in it is counted from what is in force now.</summary>
  private void _Enter(Matrix2D transform)
    => this._state = this._state with {
      Outer = transform.Then(this._World),
      World = Matrix2D.Identity,
      Unit = EmfPlusUnit.Pixel,
      PageScale = 1,
      Base = this.Clip,
      Clip = null
    };

  /// <summary>Goes back to the state saved under a number, and forgets all saved after it.</summary>
  private void _Restore(uint id, bool isContainer) {
    var index = this._saved.FindLastIndex(saved => saved.Id == id && saved.IsContainer == isContainer);
    if (index < 0)
      return;

    this._state = this._saved[index].State;
    this._saved.RemoveRange(index, this._saved.Count - index);
    this._clipIsKnown = false;
  }

  private void _CombineClip(VectorMask? area, ushort flags) => this._SetClip(this._surface.Combine(this._state.Clip, area, (EmfCombineMode)(flags >> 8 & 0xF)));

  private void _SetClip(VectorMask? clip) {
    this._state = this._state with { Clip = clip };
    this._clipIsKnown = false;
  }
}
