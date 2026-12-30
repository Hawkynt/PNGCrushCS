using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>Draws one frame of an animation.</summary>
internal sealed partial class LottieRenderer {

  private const int _MaximumDepth = 48;

  /// <summary>More work than any real frame takes, in dots looked at.</summary>
  private const long _MaximumWork = 1_500_000_000;

  /// <summary>More dots at one time than any real frame needs for layers that are put together apart.</summary>
  private const long _MaximumPixels = 1L << 26;

  /// <summary>Farther than this no effect looks beyond the edges.</summary>
  private const double _LargestReach = 1000;

  private readonly LottieScene _scene;
  private readonly double _frameRate;
  private readonly SortedSet<string> _notDrawn;
  private long _work, _pixels;
  private int _depth;

  private LottieRenderer(LottieAnimation animation) => (this._scene, this._frameRate, this._notDrawn) = (animation.Scene, animation.FrameRate, new(animation.Scene.NotDrawn, StringComparer.Ordinal));

  /// <summary>Draws a frame on a clear ground.</summary>
  /// <param name="animation">The animation.</param>
  /// <param name="index">Which frame, counting from nought.</param>
  /// <returns>The picture and what it lacks.</returns>
  public static (RawImage Picture, IReadOnlyCollection<string> NotDrawn) Render(LottieAnimation animation, int index) {
    animation.RequireDrawable();
    var renderer = new LottieRenderer(animation);
    var box = new LottieBox(0, 0, animation.Width, animation.Height);
    using var surface = new LottieSurface(box);
    renderer._Composition(renderer._scene.Root, animation.First + index, Matrix2D.Identity, surface, box);
    return (surface.ToImage(), renderer._notDrawn);
  }

  /// <summary>The picture a frame consists of, if there is nothing to it but one that fills the canvas dot for dot; else null.</summary>
  public static RawImage? WholePicture(LottieAnimation animation, int index) {
    var time = animation.First + index;
    var seen = animation.Scene.Root.Layers.Where(layer => layer.IsSeenAt(time) && layer.Kind is not (LottieLayerKind.Audio or LottieLayerKind.Null)).Take(2).ToArray();
    if (seen is not [{ Kind: LottieLayerKind.Picture, Parent: null, IsMatte: false, MatteMode: 0, BlendMode: 0, HasStyles: false, Masks.Count: 0, Effects.Count: 0 } layer])
      return null;
    if (layer.Transform.At(time, layer.FollowsPath) != LottieMatrix.Identity || layer.Transform.Opacity(time) < 1 || animation.Scene.Picture(layer.Asset) is not { } asset)
      return null;

    return (asset.Width == animation.Width || asset.Width == 0) && (asset.Height == animation.Height || asset.Height == 0)
           && asset.Picture?.Image is { } image && image.Width == animation.Width && image.Height == animation.Height ? image : null;
  }

  private void _Spend(long work) {
    if ((this._work += work) > _MaximumWork)
      throw new InvalidDataException("A frame of the animation takes more work than any real one does.");
  }

  /// <summary>Something clear to draw on, for what has to be put together apart.</summary>
  private LottieSurface _Rent(LottieBox box) {
    var pixels = (long)Math.Max(0, box.Width) * Math.Max(0, box.Height);
    if (this._pixels + pixels > _MaximumPixels)
      throw new NotSupportedException("The layers of the animation need more memory at one time than is allowed.");

    this._pixels += pixels;
    this._Spend(pixels / 4);
    return new(box);
  }

  private void _Return(LottieSurface surface) {
    this._pixels -= (long)surface.Box.Width * surface.Box.Height;
    surface.Dispose();
  }

  private void _Composition(LottieComposition composition, double time, Matrix2D place, LottieSurface target, LottieBox clip) {
    if (this._depth >= _MaximumDepth)
      throw new InvalidDataException("The compositions of the animation contain each other.");

    ++this._depth;
    for (var i = composition.Layers.Count - 1; i >= 0; --i) {
      var layer = composition.Layers[i];
      this._Spend(64);
      if (!layer.IsMatte && layer.IsSeenAt(time))
        this._Layer(composition, i, time, place, target, clip);
    }

    --this._depth;
  }

  /// <summary>Where a layer stands together with those it moves with.</summary>
  private static Matrix2D _Place(LottieComposition composition, LottieLayer layer, double time) {
    var matrix = layer.Transform.At(time, layer.FollowsPath);
    var parent = composition[layer.Parent];
    for (var i = 0; parent != null && i < composition.Layers.Count; ++i) {
      matrix = matrix.Then(parent.Transform.At(time, parent.FollowsPath));
      parent = composition[parent.Parent];
    }

    return matrix.Plane;
  }

  private void _Layer(LottieComposition composition, int index, double time, Matrix2D place, LottieSurface target, LottieBox clip) {
    var layer = composition.Layers[index];
    var matrix = _Place(composition, layer, time);
    var opacity = layer.Transform.Opacity(time);
    foreach (var effect in layer.Effects)
      if (effect is { Kind: LottieEffects.Transform, IsOff: false }) {
        matrix = LottieEffects.TransformOf(effect, time).Plane.Then(matrix);
        opacity *= Math.Clamp(effect.Number(8, time, 100) / 100, 0, 1);
      }

    matrix = matrix.Then(place);
    if (opacity <= 0 || layer.Kind is LottieLayerKind.Null or LottieLayerKind.Audio || clip.IsEmpty)
      return;

    if (!LottieBlending.IsKnown(layer.BlendMode))
      this._notDrawn.Add($"the way of blending number {layer.BlendMode}; such layers are laid over the others plainly");
    if (layer.HasStyles)
      this._notDrawn.Add("layer styles");

    var matte = this._MatteOf(composition, index);
    var masks = layer.Masks.Where(static mask => mask.Mode != "n").ToArray();
    var reach = LottieEffects.Reach(layer, time, matrix, this._notDrawn);
    if (matte == null && masks.Length == 0 && reach == null && layer.BlendMode == LottieBlending.Normal && (opacity >= 1 || layer.Kind is LottieLayerKind.Solid or LottieLayerKind.Picture)) {
      this._Content(layer, time, matrix, target, clip, opacity);
      return;
    }

    // Blurs and shadows bring in what lies beyond the edges.
    var surface = this._Rent(clip.Grown((int)Math.Ceiling(Math.Min(reach ?? 0, _LargestReach))));
    try {
      this._Content(layer, time, matrix, surface, surface.Box, 1);
      if (reach != null)
        this._Spend(LottieEffects.Apply(layer, time, matrix, surface));
      if (masks.Length > 0)
        surface.Mask(this._MaskOf(layer, masks, time, matrix, surface.Used));
      if (matte is { } cutter)
        this._CutOut(composition, cutter.Index, cutter.Mode, time, place, surface);

      target.Lay(surface, clip, (float)opacity, layer.BlendMode);
      this._Spend((long)surface.Used.Width * surface.Used.Height);
    } finally {
      this._Return(surface);
    }
  }

  /// <summary>The layer that cuts out another one.</summary>
  private (int Index, int Mode)? _MatteOf(LottieComposition composition, int index) {
    var layer = composition.Layers[index];
    foreach (var effect in layer.Effects)
      if (effect is { Kind: LottieEffects.Matte, IsOff: false } && composition[(int)effect.Number(0, 0)] is { } named && named != layer)
        return (composition.Layers.IndexOf(named), 1);

    if (layer.MatteMode is < 1 or > 4)
      return null;

    var cutter = layer.MatteLayer is { } number ? composition[number] is { } known ? composition.Layers.IndexOf(known) : -1 : index - 1;
    return cutter < 0 || cutter == index ? null : (cutter, layer.MatteMode);
  }

  private void _CutOut(LottieComposition composition, int cutter, int mode, double time, Matrix2D place, LottieSurface surface) {
    if (this._depth >= _MaximumDepth)
      throw new InvalidDataException("The layers of the animation cut out each other.");

    ++this._depth;
    var matte = this._Rent(surface.Used);
    try {
      if (composition.Layers[cutter].IsSeenAt(time))
        this._Layer(composition, cutter, time, place, matte, matte.Box);
      surface.Matte(matte, mode >= 3, mode is 2 or 4);
    } finally {
      this._Return(matte);
      --this._depth;
    }
  }

  private LottieMaskPlane _MaskOf(LottieLayer layer, LottieMask[] masks, double time, Matrix2D matrix, LottieBox box) {
    // What is taken away first is taken from the whole layer.
    var result = new LottieMaskPlane(box, masks[0].Mode is "s" or "i" ? 1 : 0);
    foreach (var mask in masks) {
      this._Spend((long)box.Width * box.Height);
      var opacity = (float)Math.Clamp(mask.Opacity.Scalar(time) / 100, 0, 1);
      var isInverted = mask.IsInverted;
      var plane = this._MaskPlane(mask, time, matrix, box);
      result.Combine(plane, mask.Mode switch {
        "s" => (all, one) => all * (1 - Strength(one)),
        "i" => (all, one) => all * Strength(one),
        "l" => (all, one) => Math.Max(all, Strength(one)),
        "d" => (all, one) => Math.Min(all, Strength(one)),
        "f" => (all, one) => Math.Abs(all - Strength(one)),
        _ => (all, one) => all + Strength(one) * (1 - all)
      });

      float Strength(float covered) => (isInverted ? 1 - covered : covered) * opacity;
    }

    return result;
  }

  private LottieMaskPlane _MaskPlane(LottieMask mask, double time, Matrix2D matrix, LottieBox box) {
    // An open line encloses nothing.
    if (mask.Path.At(time) is not { IsClosed: true } path)
      return new(box, 0);

    var outline = new LottieOutline();
    path.Flatten(outline, matrix);
    var (plane, work) = LottieMaskPlane.Of(outline, FillRule.NonZero, box);
    this._Spend(work);
    if (mask.Expansion.Scalar(time) is 0 or double.NaN)
      return plane;

    // Widening adds the line around it, narrowing takes that away.
    var expansion = mask.Expansion.Scalar(time);
    var line = new LottieOutline();
    path.Flatten(line, Matrix2D.Identity, matrix.MeanScale);
    var (edge, edgeWork) = LottieMaskPlane.Of(LottieStroke.Outline(line, Math.Abs(expansion) * 2, LottieCap.Flat, LottieJoin.Miter, 4, [], 0, matrix), FillRule.NonZero, box);
    this._Spend(edgeWork);
    plane.Combine(edge, expansion > 0 ? Math.Max : static (all, one) => Math.Min(all, 1 - one));
    return plane;
  }

  private void _Content(LottieLayer layer, double time, Matrix2D matrix, LottieSurface target, LottieBox clip, double opacity) {
    switch (layer.Kind) {
      case LottieLayerKind.Composition:
        if (this._scene.Composition(layer.Asset) is { } composition)
          this._Nested(layer, composition, time, matrix, target, clip);
        break;
      case LottieLayerKind.Solid:
        this._Spend(target.Paint(LottieOutline.Rectangle(layer.Width, layer.Height, matrix), FillRule.NonZero, clip, new LottiePlainPaint(_Colour(layer.Colour) * (float)opacity), LottieBlending.Normal));
        break;
      case LottieLayerKind.Picture:
        this._Picture(layer, matrix, target, clip, opacity);
        break;
      case LottieLayerKind.Shapes:
        this._Shapes(layer.Shapes, time, matrix, target, clip);
        break;
      case LottieLayerKind.Text:
        this._Text(layer, time, matrix, target, clip);
        break;
      case LottieLayerKind.Camera:
        this._notDrawn.Add("the camera; everything is looked at from straight ahead");
        break;
      default:
        this._notDrawn.Add($"layers of kind {(int)layer.Kind}");
        break;
    }
  }

  private void _Nested(LottieLayer layer, LottieComposition composition, double time, Matrix2D matrix, LottieSurface target, LottieBox clip) {
    var inner = (time - layer.Start) / layer.Stretch;
    if (layer.TimeRemapping != null) {
      inner = layer.TimeRemapping.Scalar(time) * this._frameRate;

      // At its very end the last frame stays.
      if (inner == layer.End)
        inner = layer.End - 1;
    }

    var outline = LottieOutline.Rectangle(layer.Width, layer.Height, matrix);
    var isUpright = matrix is { B: 0, C: 0 };
    if (isUpright && !composition.HasBlending) {
      var (left, right) = (Math.Min(outline.Points[0].X, outline.Points[2].X), Math.Max(outline.Points[0].X, outline.Points[2].X));
      var (top, bottom) = (Math.Min(outline.Points[0].Y, outline.Points[2].Y), Math.Max(outline.Points[0].Y, outline.Points[2].Y));
      if (_IsWhole(left) && _IsWhole(top) && _IsWhole(right) && _IsWhole(bottom)
          || left <= clip.Left && top <= clip.Top && right >= clip.Right && bottom >= clip.Bottom) {
        this._Composition(composition, inner, matrix, target, clip.And(new((int)Math.Round(left), (int)Math.Round(top), (int)Math.Round(right), (int)Math.Round(bottom))));
        return;
      }
    }

    var surface = this._Rent(clip);
    try {
      this._Composition(composition, inner, matrix, surface, clip);
      if (!surface.Used.IsEmpty) {
        var (plane, work) = LottieMaskPlane.Of(outline, FillRule.NonZero, surface.Used);
        surface.Mask(plane);
        this._Spend(work + (long)surface.Used.Width * surface.Used.Height * 2);
      }

      target.Lay(surface, clip, 1, LottieBlending.Normal);
    } finally {
      this._Return(surface);
    }

    static bool _IsWhole(double value) => Math.Abs(value - Math.Round(value)) < 1e-3;
  }

  private void _Picture(LottieLayer layer, Matrix2D matrix, LottieSurface target, LottieBox clip, double opacity) {
    if (this._scene.Picture(layer.Asset) is not { } asset)
      return;
    if (asset.Picture is not { } picture) {
      this._notDrawn.Add("pictures that are not in the file or cannot be read");
      return;
    }

    // The picture fills its place, and what sticks out is cut off.
    var (width, height) = (asset.Width > 0 ? asset.Width : picture.Width, asset.Height > 0 ? asset.Height : picture.Height);
    var scale = Math.Max(width / picture.Width, height / picture.Height);
    var place = new Matrix2D(scale, 0, 0, scale, (width - picture.Width * scale) / 2, (height - picture.Height * scale) / 2).Then(matrix);
    if (place.Inverse is { } back)
      this._Spend(target.Paint(LottieOutline.Rectangle(width, height, matrix), FillRule.NonZero, clip, new LottiePicturePaint(picture, (float)opacity, back), LottieBlending.Normal));
  }

  /// <summary>A colour like <c>#1a2b3c</c>.</summary>
  private static Vector4 _Colour(string text) {
    var digits = text.AsSpan().TrimStart('#');
    if (!uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
      return new(0, 0, 0, 1);

    if (digits.Length == 3)
      return new((value >> 8 & 15) / 15f, (value >> 4 & 15) / 15f, (value & 15) / 15f, 1);
    if (digits.Length == 8)
      value >>= 8;
    return new((value >> 16 & 255) / 255f, (value >> 8 & 255) / 255f, (value & 255) / 255f, 1);
  }

  private static Vector4 _Premultiplied((double Red, double Green, double Blue) colour, double opacity)
    => new Vector4((float)Math.Clamp(colour.Red, 0, 1), (float)Math.Clamp(colour.Green, 0, 1), (float)Math.Clamp(colour.Blue, 0, 1), 1) * (float)opacity;
}
