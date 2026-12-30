using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>An entry in the list of what a shape layer is made of. The list is read from its end: what stands further up lies on top.</summary>
internal abstract class LottieItem {
  /// <summary>Whether something in it mixes with what lies below.</summary>
  public virtual bool HasBlending => false;
}

/// <summary>Entries with a transform in common.</summary>
internal sealed class LottieGroup(List<LottieItem> items, LottieTransform? transform, int blendMode) : LottieItem {
  public List<LottieItem> Items => items;
  public LottieTransform? Transform => transform;
  public int BlendMode => blendMode;
  public override bool HasBlending { get; } = blendMode != LottieBlending.Normal || items.Exists(static item => item.HasBlending);
}

/// <summary>What comes before it, drawn several times.</summary>
internal sealed class LottieRepeater(JsonElement element, LottieContext context) : LottieItem {
  public LottieProperty Copies { get; } = LottieProperty.Read(element.Member("c"), context, 0);
  public LottieProperty Offset { get; } = LottieProperty.Read(element.Member("o"), context, 0);
  public LottieTransform Transform { get; } = new(element.Member("tr"), context);

  /// <summary>Whether later copies lie below earlier ones.</summary>
  public bool IsAbove { get; } = element.Member("m").Integer(1) == 1;
}

/// <summary>A figure.</summary>
internal abstract class LottieShape : LottieItem {
  public abstract LottiePath? At(double time);
}

internal sealed class LottieFreeShape(LottiePathProperty path) : LottieShape {
  public override LottiePath? At(double time) => path.At(time);
}

internal sealed class LottieRectangle(JsonElement element, LottieContext context) : LottieShape {

  private readonly LottieProperty _centre = LottieProperty.Read(element.Member("p"), context, 0, 0);
  private readonly LottieProperty _size = LottieProperty.Read(element.Member("s"), context, 0, 0);
  private readonly LottieProperty _radius = LottieProperty.Read(element.Member("r"), context, 0);
  private readonly bool _isReversed = element.Member("d").Integer(1) == 3;

  public override LottiePath At(double time) {
    var (centre, size) = (this._centre.Point(time), this._size.Point(time) * 0.5);
    var radius = Math.Min(Math.Min(size.X, size.Y), this._radius.Scalar(time));
    var handle = radius * (1 - LottiePath.Roundness);
    var (left, top, right, bottom) = (centre.X - size.X, centre.Y - size.Y, centre.X + size.X, centre.Y + size.Y);

    // Begins below the upper right corner and runs clockwise.
    List<LottieVertex> vertices = radius == 0
      ? [new(new(right, top)), new(new(right, bottom)), new(new(left, bottom)), new(new(left, top))]
      : [
        Corner(right, top + radius, right, top + handle, false), Corner(right, bottom - radius, right, bottom - handle, true),
        Corner(right - radius, bottom, right - handle, bottom, false), Corner(left + radius, bottom, left + handle, bottom, true),
        Corner(left, bottom - radius, left, bottom - handle, false), Corner(left, top + radius, left, top + handle, true),
        Corner(left + radius, top, left + handle, top, false), Corner(right - radius, top, right - handle, top, true)
      ];
    return new(true, this._isReversed ? LottieEllipse.Reversed(vertices) : vertices);

    static LottieVertex Corner(double x, double y, double handleX, double handleY, bool isLeaving) => isLeaving ? new(new(x, y), new(x, y), new(handleX, handleY)) : new(new(x, y), new(handleX, handleY), new(x, y));
  }
}

internal sealed class LottieEllipse(JsonElement element, LottieContext context) : LottieShape {

  private readonly LottieProperty _centre = LottieProperty.Read(element.Member("p"), context, 0, 0);
  private readonly LottieProperty _size = LottieProperty.Read(element.Member("s"), context, 0, 0);
  private readonly bool _isReversed = element.Member("d").Integer(1) == 3;

  public override LottiePath At(double time) {
    var (centre, size) = (this._centre.Point(time), this._size.Point(time) * 0.5);
    var (x, y) = (size.X * LottiePath.Roundness, size.Y * LottiePath.Roundness);

    // Begins at the top and runs clockwise.
    List<LottieVertex> vertices = [Corner(0, -size.Y, x, 0), Corner(size.X, 0, 0, y), Corner(0, size.Y, -x, 0), Corner(-size.X, 0, 0, -y)];
    return new(true, this._isReversed ? Reversed(vertices) : vertices);

    LottieVertex Corner(double atX, double atY, double handleX, double handleY) {
      LottiePoint at = new(centre.X + atX, centre.Y + atY), handle = new(handleX, handleY);
      return new(at, at - handle, at + handle);
    }
  }

  /// <summary>The same figure from the same corner the other way round.</summary>
  internal static List<LottieVertex> Reversed(List<LottieVertex> vertices) {
    var result = new List<LottieVertex>(vertices.Count);
    for (var i = 0; i < vertices.Count; ++i) {
      var vertex = vertices[(vertices.Count - i) % vertices.Count];
      result.Add(new(vertex.At, vertex.Out, vertex.In));
    }

    return result;
  }
}

/// <summary>A star, or a polygon with sides of one length.</summary>
internal sealed class LottieStar(JsonElement element, LottieContext context) : LottieShape {

  private const int _MaximumCorners = 10_000;

  private readonly bool _isStar = element.Member("sy").Integer(1) == 1;
  private readonly bool _isReversed = element.Member("d").Integer(1) == 3;
  private readonly LottieProperty _corners = LottieProperty.Read(element.Member("pt"), context, 5);
  private readonly LottieProperty _centre = LottieProperty.Read(element.Member("p"), context, 0, 0);
  private readonly LottieProperty _turn = LottieProperty.Read(element.Member("r"), context, 0);
  private readonly LottieProperty _outer = LottieProperty.Read(element.Member("or"), context, 0);
  private readonly LottieProperty _outerRoundness = LottieProperty.Read(element.Member("os"), context, 0);
  private readonly LottieProperty _inner = LottieProperty.Read(element.Member("ir"), context, 0);
  private readonly LottieProperty _innerRoundness = LottieProperty.Read(element.Member("is"), context, 0);

  public override LottiePath At(double time) {
    var count = (int)Math.Clamp(Math.Floor(this._corners.Scalar(time)), 0, _MaximumCorners) * (this._isStar ? 2 : 1);
    var (centre, outer, inner) = (this._centre.Point(time), this._outer.Scalar(time), this._inner.Scalar(time));
    var (outerRoundness, innerRoundness) = (this._outerRoundness.Scalar(time) / 100, this._innerRoundness.Scalar(time) / 100);
    var direction = this._isReversed ? -1 : 1;
    var angle = -Math.PI / 2 + this._turn.Scalar(time) * Math.PI / 180;
    var vertices = new List<LottieVertex>(count);
    for (var i = 0; i < count; ++i) {
      var isOuter = !this._isStar || i % 2 == 0;
      var (radius, roundness) = isOuter ? (outer, outerRoundness) : (inner, innerRoundness);
      var (sin, cos) = Math.SinCos(angle);
      var at = new LottiePoint(centre.X + radius * cos, centre.Y + radius * sin);

      var handle = radius * 2 * Math.PI / (count * (this._isStar ? 2 : 4)) * roundness * direction;
      var along = new LottiePoint(-sin * handle, cos * handle);
      vertices.Add(new(at, at - along, at + along));
      angle += 2 * Math.PI / count * direction;
    }

    return new(true, vertices);
  }
}
