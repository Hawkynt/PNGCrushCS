using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

internal sealed partial class LottieRenderer {

  /// <summary>More copies than any repeater needs.</summary>
  private const int _MaximumCopies = 10_000;

  /// <summary>More entries than any layer has once its repeaters are written out.</summary>
  private const int _MaximumEntries = 1_000_000;

  /// <summary>More corners than the modifiers of any layer make.</summary>
  private const int _MaximumCorners = 1 << 21;

  /// <summary>A group together with those it is in.</summary>
  private sealed record Level(LottieMatrix Matrix, Level? Outer, int Depth) {
    /// <summary>The way from here to an outer group.</summary>
    public LottieMatrix To(Level outer) {
      var (matrix, level) = (LottieMatrix.Identity, this);
      for (; level.Depth > outer.Depth && level.Outer != null; level = level.Outer)
        matrix = matrix.Then(level.Matrix);
      return matrix;
    }
  }

  /// <summary>A figure as the modifiers leave it.</summary>
  private sealed record Drawn(List<LottiePath> Paths, Level Level);

  private abstract record Painted;

  /// <summary>Everything one entry paints: the figures that stand before it, also those in groups.</summary>
  private sealed record PaintedStyle(LottieStyle Style, Level Level, List<Drawn> Shapes) : Painted;

  private sealed record PaintedGroup(Level Level, double Opacity, int BlendMode, List<Painted> Parts) : Painted;

  /// <summary>Goes through the entries of a layer once and notes what paints what.</summary>
  private sealed class ShapeWalk(double time) {

    private readonly List<PaintedStyle> _styles = [];
    private readonly List<(LottieModifier Modifier, List<Drawn> Shapes)> _open = [];
    private readonly List<(LottieModifier Modifier, List<Drawn> Shapes)> _modifiers = [];
    private int _entries;

    public PaintedGroup Run(List<LottieItem> items) {
      var root = new PaintedGroup(new(LottieMatrix.Identity, null, 0), 1, LottieBlending.Normal, []);
      this._Walk(items, items.Count, root);

      // The modifier nearest to a figure changes it first.
      var corners = 0L;
      for (var i = this._modifiers.Count - 1; i >= 0; --i) {
        var (modifier, shapes) = this._modifiers[i];
        modifier.Apply(shapes.ConvertAll(static shape => shape.Paths), time);
        foreach (var shape in shapes)
          foreach (var path in shape.Paths)
            corners += path.Vertices.Count + 1;
        if (corners > _MaximumCorners)
          throw new InvalidDataException("The figures of a layer have more corners than can be drawn.");
      }

      return root;
    }

    private void _Walk(List<LottieItem> items, int count, PaintedGroup group) {
      var (styles, modifiers) = (this._styles.Count, this._open.Count);
      for (var i = count - 1; i >= 0; --i) {
        if (++this._entries > _MaximumEntries)
          throw new InvalidDataException("The repeaters of a layer make more copies than can be drawn.");

        switch (items[i]) {
          case LottieStyle style: {
            var painted = new PaintedStyle(style, group.Level, []);
            this._styles.Add(painted);
            group.Parts.Add(painted);
            break;
          }
          case LottieModifier modifier: {
            var entry = (modifier, new List<Drawn>());
            this._open.Add(entry);
            this._modifiers.Add(entry);
            break;
          }
          case LottieShape shape when shape.At(time) is { } path: {
            var drawn = new Drawn([path], group.Level);
            this._entries += this._styles.Count + this._open.Count;
            foreach (var style in this._styles)
              style.Shapes.Add(drawn);
            foreach (var (_, shapes) in this._open)
              shapes.Add(drawn);
            break;
          }
          case LottieGroup inner:
            this._Group(inner.Items, inner.Items.Count, inner.Transform?.At(time) ?? LottieMatrix.Identity, inner.Transform?.Opacity(time) ?? 1, inner.BlendMode, group);
            break;
          case LottieRepeater repeater:
            this._Repeat(repeater, items, i, group);
            i = 0;
            break;
        }
      }

      this._styles.RemoveRange(styles, this._styles.Count - styles);
      this._open.RemoveRange(modifiers, this._open.Count - modifiers);
    }

    private void _Group(List<LottieItem> items, int count, LottieMatrix matrix, double opacity, int blendMode, PaintedGroup outer) {
      var group = new PaintedGroup(new(matrix, outer.Level, outer.Level.Depth + 1), opacity, blendMode, []);
      this._Walk(items, count, group);
      outer.Parts.Add(group);
    }

    /// <summary>Puts copies of all entries before a repeater in their place.</summary>
    private void _Repeat(LottieRepeater repeater, List<LottieItem> items, int count, PaintedGroup group) {
      var copies = (int)Math.Clamp(Math.Ceiling(repeater.Copies.Scalar(time)), 0, _MaximumCopies);
      var offset = repeater.Offset.Scalar(time);
      var (start, end) = (repeater.Transform.StartOpacity.Scalar(time) / 100, repeater.Transform.EndOpacity.Scalar(time) / 100);
      for (var i = 0; i < copies; ++i) {
        // Painted first is what lies lowest.
        var number = repeater.IsAbove ? copies - 1 - i : i;
        var opacity = copies == 1 ? start : start + (end - start) * number / (copies - 1);
        this._Group(items, count, repeater.Transform.Repeated(time, offset + number), Math.Clamp(opacity, 0, 1), LottieBlending.Normal, group);
      }
    }
  }

  private void _Shapes(List<LottieItem> items, double time, Matrix2D matrix, LottieSurface target, LottieBox clip)
    => this._Painted(new ShapeWalk(time).Run(items), time, matrix, target, clip, 1);

  private void _Painted(PaintedGroup group, double time, Matrix2D outer, LottieSurface target, LottieBox clip, double opacity) {
    var matrix = group.Level.Matrix.Plane.Then(outer);
    opacity *= group.Opacity;
    if (opacity <= 0 || group.Parts.Count == 0)
      return;

    // What overlaps in a group must not show through where the group as a whole is clear.
    if (group.BlendMode == LottieBlending.Normal && (opacity >= 1 || _IsSingle(group))) {
      this._Parts(group, time, matrix, target, clip, opacity);
      return;
    }

    var surface = this._Rent(clip);
    try {
      this._Parts(group, time, matrix, surface, clip, 1);
      target.Lay(surface, clip, (float)opacity, group.BlendMode);
      this._Spend((long)surface.Used.Width * surface.Used.Height);
    } finally {
      this._Return(surface);
    }
  }

  private static bool _IsSingle(PaintedGroup group) => group.Parts is [var part] && (part is PaintedStyle || part is PaintedGroup { BlendMode: LottieBlending.Normal } inner && _IsSingle(inner));

  private void _Parts(PaintedGroup group, double time, Matrix2D matrix, LottieSurface target, LottieBox clip, double opacity) {
    foreach (var part in group.Parts)
      if (part is PaintedGroup inner)
        this._Painted(inner, time, matrix, target, clip, opacity);
      else if (part is PaintedStyle style)
        this._Style(style, time, matrix, target, clip, opacity);
  }

  private void _Style(PaintedStyle painted, double time, Matrix2D matrix, LottieSurface target, LottieBox clip, double opacity) {
    var style = painted.Style;
    opacity *= Math.Clamp(style.Opacity.Scalar(time) / 100, 0, 1);
    var width = style.Width.Scalar(time);
    if (opacity <= 0 || painted.Shapes.Count == 0 || style.IsStroke && width <= 0)
      return;

    var (scale, outline) = (matrix.MeanScale, new LottieOutline());
    foreach (var shape in painted.Shapes) {
      var place = shape.Level.To(painted.Level).Plane;
      foreach (var path in shape.Paths)
        path.Flatten(outline, style.IsStroke ? place : place.Then(matrix), style.IsStroke ? scale : 1);
    }

    this._Spend(outline.Points.Count);
    if (style.IsStroke) {
      var (dashes, offset) = style.Dashes(time);
      outline = LottieStroke.Outline(outline, width, style.Cap, style.Join, style.MiterLimit.Scalar(time), dashes, offset, matrix);
    }

    LottiePaint paint;
    if (style.Gradient == null)
      paint = new LottiePlainPaint(_Premultiplied(style.Colour(time), opacity));
    else if (matrix.Inverse is { } back)
      paint = new LottieGradientPaint(style.Gradient, style.Gradient.Shades(time, opacity), time, back);
    else
      return;

    this._Spend(target.Paint(outline, style.IsStroke ? FillRule.NonZero : style.Rule, clip, paint, style.BlendMode));
  }

  private void _Text(LottieLayer layer, double time, Matrix2D matrix, LottieSurface target, LottieBox clip) {
    var text = layer.Text!;
    var path = text.Path is { } way && way.Mask >= 0 && way.Mask < layer.Masks.Count ? layer.Masks[way.Mask].Path.At(time) : null;
    var letters = LottieTextLayout.Letters(text, this._scene.Fonts, time, path, out var isComplete);
    if (!isComplete)
      this._notDrawn.Add("letters whose outlines the file does not bring along");
    if (letters.Count > 0 && this._scene.Fonts.HasStandIns)
      this._notDrawn.Add("the fonts of texts without outlines, for which similar ones stand in");

    var isStrokeOnTop = text.At(time) is { IsStrokeOnTop: true };
    foreach (var letter in letters) {
      var place = letter.Matrix.Plane.Then(matrix);
      if (isStrokeOnTop)
        Fill();
      if (letter.Stroke != null && letter.StrokeWidth > 0) {
        var line = new LottieOutline();
        foreach (var figure in letter.Paths)
          figure.Flatten(line, Matrix2D.Identity, place.MeanScale);
        Paint(LottieStroke.Outline(line, letter.StrokeWidth, LottieCap.Flat, LottieJoin.Round, 4, [], 0, place), letter.Stroke);
      }

      if (!isStrokeOnTop)
        Fill();

      void Fill() {
        if (letter.Fill == null)
          return;

        var outline = new LottieOutline();
        foreach (var figure in letter.Paths)
          figure.Flatten(outline, place);
        Paint(outline, letter.Fill);
      }

      void Paint(LottieOutline outline, double[] colour)
        => this._Spend(target.Paint(outline, FillRule.NonZero, clip, new LottiePlainPaint(_Premultiplied((colour[0], colour[1], colour[2]), letter.Opacity)), LottieBlending.Normal));
    }
  }
}
