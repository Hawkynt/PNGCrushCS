using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>How a line looks. Lengths are hundredths of a millimetre.</summary>
internal sealed record OdgLineStyle(EmfPen Pen, Rgba32 Colour) {

  /// <summary>The shape at the start and at the end of an open line.</summary>
  public OdgMarker? Start { get; init; }

  public OdgMarker? End { get; init; }
}

/// <summary>A shape at an end of a line: it points up and is as wide as told.</summary>
/// <param name="Shape">The shape in coordinates of its own.</param>
/// <param name="Width">How wide it is drawn.</param>
/// <param name="IsCentred">Whether the end of the line lies in its middle instead of at its tip.</param>
internal sealed record OdgMarker(VectorPath Shape, double Width, bool IsCentred) {

  /// <summary>How long the shape is when drawn.</summary>
  public double Length => this.Shape.Bounds is { } box && box.MaxX > box.MinX ? (box.MaxY - box.MinY) * this.Width / (box.MaxX - box.MinX) : 0;
}

/// <summary>Puts areas, lines, pictures and text of a page onto the surface.</summary>
/// <param name="surface">What is drawn on.</param>
/// <param name="page">Brings hundredths of a millimetre on the page to pixels.</param>
/// <param name="only">The one colour everything is drawn in, as for a shadow.</param>
internal sealed class OdgPainter(EmfSurface surface, Matrix2D page, Rgba32? only = null) {

  public EmfSurface Surface => surface;

  public Matrix2D Page => page;

  /// <summary>How many pixels a hundredth of a millimetre has.</summary>
  public double Scale => page.MeanScale;

  /// <summary>Whether everything is drawn in one colour.</summary>
  public bool IsSilhouette => only != null;

  /// <summary>Whether text without a colour stands on a dark ground.</summary>
  public bool IsOnDark { get; set; }

  public void Fill(VectorPath path, FillRule rule, VectorPaint paint, VectorMask? clip = null)
    => surface.Fill(path, rule, only is { } colour ? new _Silhouette(paint, colour) : paint, clip);

  public void Fill(EmfPath path, Matrix2D place, FillRule rule, VectorPaint paint) => this.Fill(path.Flatten(place.Then(page)), rule, paint);

  private sealed class _Silhouette(VectorPaint paint, Rgba32 colour) : VectorPaint {
    public override bool IsUniform => paint.IsUniform;
    public override Rgba32 At(double x, double y) => colour.WithOpacity(paint.At(x, y).A / 255.0);
  }

  /// <summary>Draws a line with what stands at its ends.</summary>
  public void Stroke(EmfPath path, Matrix2D place, OdgLineStyle line) {
    var paint = VectorPaint.Solid(line.Colour);
    if (line.Start == null && line.End == null) {
      this.Fill(EmfStroke.Outline(path, line.Pen, place.Then(page), page), FillRule.NonZero, paint);
      return;
    }

    // Shapes at the ends and lines are placed on the page, where their widths are given.
    var tolerance = Matrix2D.Scaling(1 / this.Scale, 1 / this.Scale);
    var fine = path.Flatten(place.Then(Matrix2D.Scaling(this.Scale, this.Scale)));
    var rest = new EmfPath();
    foreach (var (xs, ys, closed) in fine.SubPaths) {
      var points = Enumerable.Range(0, xs.Length).Select(i => tolerance.Apply(xs.Span[i], ys.Span[i])).ToList();
      if (!closed && points.Count > 1) {
        this._Mark(points, line.Start, paint);
        points.Reverse();
        this._Mark(points, line.End, paint);
        points.Reverse();
      }

      rest.AddPolygon([.. points], closed);
    }

    this.Fill(EmfStroke.Outline(rest, line.Pen, page, page), FillRule.NonZero, paint);
  }

  /// <summary>Draws the shape at the start of a line and takes away the piece of the line it stands for.</summary>
  private void _Mark(List<(double X, double Y)> points, OdgMarker? marker, VectorPaint paint) {
    if (marker is not { Width: > 0, Length: > 0 } || marker.Shape.Bounds is not { } box)
      return;

    var scale = marker.Width / (box.MaxX - box.MinX);
    var docked = marker.IsCentred ? marker.Length / 2 : 0;
    var consumed = marker.Length - docked;
    var head = points[0];
    var tail = points[^1];
    var left = consumed;
    var at = 1;
    for (; at < points.Count; ++at) {
      var (dx, dy) = (points[at].X - points[at - 1].X, points[at].Y - points[at - 1].Y);
      var length = Math.Sqrt(dx * dx + dy * dy);
      if (length >= left && length > 0) {
        tail = (points[at - 1].X + dx * left / length, points[at - 1].Y + dy * left / length);
        break;
      }

      left -= length;
    }

    var angle = Math.Atan2(head.Y - tail.Y, head.X - tail.X) + Math.PI / 2;
    var place = Matrix2D.Translation(-(box.MinX + box.MaxX) / 2, -box.MinY)
      .Then(Matrix2D.Scaling(scale, scale))
      .Then(Matrix2D.Translation(0, -docked))
      .Then(Matrix2D.Rotation(angle))
      .Then(Matrix2D.Translation(head.X, head.Y));
    this.Fill(_Placed(marker.Shape, place.Then(page)), FillRule.EvenOdd, paint);

    // A line that is shorter than the shape at its end keeps a trace of itself, so that its other end knows the way.
    if (at >= points.Count)
      return;

    points.RemoveRange(0, at);
    // Eight tenths leave the shape an overlap with the line, so that no gap shows between them.
    points.Insert(0, _Between(head, tail, marker.IsCentred ? 0 : 0.8));
  }

  private static (double X, double Y) _Between((double X, double Y) from, (double X, double Y) to, double share) => (from.X + (to.X - from.X) * share, from.Y + (to.Y - from.Y) * share);

  private static VectorPath _Placed(VectorPath path, Matrix2D place) {
    var result = new VectorPath();
    foreach (var (xs, ys, _) in path.SubPaths) {
      for (var i = 0; i < xs.Length; ++i) {
        var (x, y) = place.Apply(xs.Span[i], ys.Span[i]);
        if (i == 0)
          result.MoveTo(x, y);
        else
          result.LineTo(x, y);
      }

      result.Close();
    }

    return result;
  }

  /// <summary>Draws a picture into a rectangle at the origin.</summary>
  /// <param name="image">The picture in <see cref="PixelFormat.Rgba32"/>.</param>
  /// <param name="width">How wide the rectangle is.</param>
  /// <param name="height">How high it is.</param>
  /// <param name="part">The part of the picture that fills it, in pixels; it may reach beyond the picture.</param>
  /// <param name="place">Brings the rectangle onto the page.</param>
  /// <param name="opacity">How much of the picture is seen.</param>
  public void Picture(RawImage image, double width, double height, (double X, double Y, double Width, double Height) part, Matrix2D place, double opacity) {
    if (part.Width <= 0 || part.Height <= 0 || width == 0 || height == 0)
      return;

    var toPage = Matrix2D.Translation(-part.X, -part.Y).Then(Matrix2D.Scaling(width / part.Width, height / part.Height)).Then(place);
    if (toPage.Then(page).Inverse is not { } toImage)
      return;

    var (left, top) = (Math.Max(0, part.X), Math.Max(0, part.Y));
    var (right, bottom) = (Math.Min(image.Width, part.X + part.Width), Math.Min(image.Height, part.Y + part.Height));
    if (right <= left || bottom <= top)
      return;

    var outline = new EmfPath();
    outline.AddRectangle(left, top, right - left, bottom - top);
    VectorPaint paint = new EmfImagePaint(image, toImage, EmfWrapMode.Clamp, (left, top, right - left, bottom - top));
    this.Fill(outline, toPage, FillRule.NonZero, opacity < 1 ? new OdgVeiledPaint(paint, VectorPaint.Solid(Rgba32.Black.WithOpacity(opacity))) : paint);
  }

  /// <summary>Draws text whose top left corner is at the origin.</summary>
  public void Text(OdgTextLayout layout, Matrix2D place, bool keepsUpright = false) {
    var toSurface = place.Then(page);
    foreach (var line in layout.Lines) {
      foreach (var piece in line.Pieces)
        if (piece.Style.Highlight is { } highlight)
          this._Box(piece.X, line.Baseline - piece.Style.Face.Ascent * piece.Style.Size, piece.Width, (piece.Style.Face.Ascent + piece.Style.Face.Descent) * piece.Style.Size, toSurface, highlight);

      if (line.Label is { Label.Picture: { } picture } mark)
        this.Picture(picture, mark.Label.Size.Width, mark.Label.Size.Height, (0, 0, picture.Width, picture.Height), Matrix2D.Translation(mark.X, line.Baseline - mark.Label.Size.Height).Then(place), 1);

      foreach (var piece in line.Pieces)
        this._Piece(piece, line.Baseline, toSurface, keepsUpright);
    }
  }

  private void _Piece(OdgPiece piece, double baseline, Matrix2D toSurface, bool keepsUpright) {
    var style = piece.Style;
    var colour = style.Colour ?? (this.IsOnDark ? Rgba32.White : Rgba32.Black);
    var glyphs = new EmfPath();
    var x = piece.X;
    for (var i = 0; i < piece.Codes.Length; ++i) {
      var code = piece.Codes[i];
      if (code is not (' ' or 0xA0 or 0x200B or 0xAD) && code >= ' ') {
        var size = style.DrawnSize;
        var place = Matrix2D.Scaling(size * style.Stretch, size);

        // In lines that run down the page ideographs stand upright.
        if (keepsUpright && OdgTextLayout.IsIdeograph(code))
          place = place.Then(Matrix2D.Translation(-size / 2, size * 0.38)).Then(Matrix2D.Rotation(-Math.PI / 2)).Then(Matrix2D.Translation(size / 2, -size * 0.38));
        style.Face.Draw(glyphs, code, place.Then(Matrix2D.Translation(x, baseline - style.Rise)));
      }

      x += piece.Advances[i];
    }

    var width = x - piece.X;
    if (style.HasShadow && !this.IsSilhouette) {
      // The shadow of text is an eighth of its lines' thickness of the text away, and grey unless the text is so itself.
      var away = 1 + (style.Size - 200) / 300;
      this._Lines(piece.X, width, baseline, style, toSurface, _Grey, away);
      this.Fill(glyphs.Flatten(Matrix2D.Translation(away, away).Then(toSurface)), FillRule.NonZero, VectorPaint.Solid(_Grey.WithOpacity(colour.A / 255.0)));
    }

    if (style.IsOutlined) {
      this.Fill(glyphs.Flatten(toSurface), FillRule.NonZero, VectorPaint.Solid(Rgba32.White));
      this.Fill(EmfStroke.Outline(glyphs, new() { Width = 0 }, toSurface, toSurface), FillRule.NonZero, VectorPaint.Solid(colour));
    } else
      this.Fill(glyphs.Flatten(toSurface), FillRule.NonZero, VectorPaint.Solid(colour));

    this._Lines(piece.X, width, baseline, style, toSurface, colour, 0);
  }

  private static readonly Rgba32 _Grey = new(192, 192, 192, 255);

  private void _Lines(double x, double width, double baseline, OdgRunStyle style, Matrix2D toSurface, Rgba32 colour, double away) {
    var (under, through, over) = style.Lines;
    var thick = style.Size * EmfFace.LineWidth;
    Draw(under, baseline + style.Size * EmfFace.Underline, style.LineColour ?? colour, 1);
    Draw(through, baseline - style.Rise + style.DrawnSize * EmfFace.StrikeOut, colour, 0);
    Draw(over, baseline - style.Size * style.Face.Ascent, colour, -1);

    void Draw(int count, double y, Rgba32 of, int grows) {
      if (count == 1)
        this._Box(x + away, y + away, width, thick, toSurface, of);
      else if (count == 2)
        for (var i = 0; i < 2; ++i)
          this._Box(x + away, y + away + (i * 2 - (grows == 0 ? 0.5 : 0)) * thick * 0.6, width, thick * 0.6, toSurface, of);
    }
  }

  private void _Box(double x, double y, double width, double height, Matrix2D toSurface, Rgba32 colour) {
    if (width <= 0 || height <= 0)
      return;

    var box = new EmfPath();
    box.AddRectangle(x, y, width, height);
    this.Fill(box.Flatten(toSurface), FillRule.NonZero, VectorPaint.Solid(colour));
  }

  /// <summary>Draws something in one colour, softened at its edges.</summary>
  /// <param name="offset">How far it is moved on the page.</param>
  /// <param name="colour">The colour, with how much of it is seen.</param>
  /// <param name="blur">How far its edges run out.</param>
  /// <param name="draw">Draws it.</param>
  public void Shadow((double X, double Y) offset, Rgba32 colour, double blur, Action<OdgPainter> draw) {
    var moved = Matrix2D.Translation(offset.X, offset.Y).Then(page);
    if (colour.A == 255 && blur <= 0) {
      draw(new(surface, moved, colour));
      return;
    }

    // What lies on top of one another is one shadow, so it is drawn by itself first.
    var apart = new EmfSurface(surface.Width, surface.Height, default, surface);
    draw(new(apart, moved, colour with { A = 255 }));
    this._Everything(VectorPaint.Solid(colour), this._MaskOf(PixelConverter.Convert(apart.ToRawImage(), PixelFormat.Rgba32), blur));
  }

  /// <summary>Lets the colour of light shine from behind something.</summary>
  /// <param name="colour">The colour, with how much of it is seen.</param>
  /// <param name="reach">How far it shines.</param>
  /// <param name="draw">Draws what it shines from.</param>
  public void Glow(Rgba32 colour, double reach, Action<OdgPainter> draw) {
    var apart = new EmfSurface(surface.Width, surface.Height, default, surface);
    draw(new(apart, page, colour with { A = 255 }));

    // The shape grows by half of the reach and its edge is softened over the other half.
    this._Everything(VectorPaint.Solid(colour), this._MaskOf(PixelConverter.Convert(apart.ToRawImage(), PixelFormat.Rgba32), reach / 2, reach / 2));
  }

  /// <summary>Draws something that fades towards its edges.</summary>
  /// <param name="reach">How far from the edge it begins to fade.</param>
  /// <param name="draw">Draws it.</param>
  public void Fade(double reach, Action<OdgPainter> draw) {
    var apart = new EmfSurface(surface.Width, surface.Height, default, surface);
    draw(new(apart, page) { IsOnDark = this.IsOnDark });
    var image = PixelConverter.Convert(apart.ToRawImage(), PixelFormat.Rgba32);
    this._Everything(new EmfImagePaint(image, Matrix2D.Identity, EmfWrapMode.Clamp, null, true), this._MaskOf(image, reach, -reach));
  }

  private void _Everything(VectorPaint paint, VectorMask mask) {
    var all = new VectorPath();
    all.AddRectangle(0, 0, surface.Width, surface.Height);
    surface.Fill(all, FillRule.NonZero, paint, mask);
  }

  /// <summary>What a picture covers.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="blur">The distance its edges run out over, to either side.</param>
  /// <param name="growth">How far it is made larger before that, or smaller.</param>
  private VectorMask _MaskOf(RawImage image, double blur, double growth = 0) {
    var mask = surface.Nothing();
    for (var i = 0; i < mask.Coverage.Length; ++i)
      mask.Coverage[i] = image.PixelData[4 * i + 3];

    var reach = (int)Math.Clamp(Math.Round(growth * this.Scale), -512, 512);
    if (reach != 0) {
      surface.CountWork(4L * surface.Width * surface.Height);
      _Grow(mask.Coverage, surface.Width, surface.Height, 1, surface.Width, reach);
      _Grow(mask.Coverage, surface.Height, surface.Width, surface.Width, 1, reach);
    }

    var radius = (int)Math.Min(Math.Round(blur * this.Scale / 2), 512);
    if (radius <= 0)
      return mask;

    surface.CountWork(6L * surface.Width * surface.Height);
    for (var i = 0; i < 2; ++i) {
      _Blur(mask.Coverage, surface.Width, surface.Height, 1, surface.Width, radius);
      _Blur(mask.Coverage, surface.Height, surface.Width, surface.Width, 1, radius);
    }

    return mask;
  }

  /// <summary>Gives every place the most its neighbours along rows or columns have, or the least where the reach is negative.</summary>
  private static void _Grow(byte[] data, int length, int rows, int step, int stride, int reach) {
    var flip = (byte)(reach < 0 ? 255 : 0);
    reach = Math.Abs(reach);

    // The places that may still be the most of a window, the largest first. Outside of the page there is nothing.
    var line = new byte[length + reach];
    var candidates = new int[length + reach];
    for (var row = 0; row < rows; ++row) {
      var start = row * stride;
      line.AsSpan(length).Fill(flip);
      for (var i = 0; i < length; ++i)
        line[i] = (byte)(data[start + i * step] ^ flip);

      var (first, last) = (0, -1);
      for (var i = 0; i < length + reach; ++i) {
        while (last >= first && line[candidates[last]] <= line[i])
          --last;
        candidates[++last] = i;
        if (i < reach)
          continue;
        while (candidates[first] < i - 2 * reach)
          ++first;
        data[start + (i - reach) * step] = (byte)((i < 2 * reach ? Math.Max(line[candidates[first]], flip) : line[candidates[first]]) ^ flip);
      }
    }
  }

  /// <summary>Gives every place the mean of its neighbours along rows or columns.</summary>
  private static void _Blur(byte[] data, int length, int rows, int step, int stride, int radius) {
    var line = new byte[length];
    for (var row = 0; row < rows; ++row) {
      var start = row * stride;
      for (var i = 0; i < length; ++i)
        line[i] = data[start + i * step];

      var sum = 0;
      for (var i = 0; i < Math.Min(radius, length); ++i)
        sum += line[i];
      for (var i = 0; i < length; ++i) {
        if (i + radius < length)
          sum += line[i + radius];
        if (i - radius - 1 >= 0)
          sum -= line[i - radius - 1];
        data[start + i * step] = (byte)(sum / (2 * radius + 1));
      }
    }
  }
}
