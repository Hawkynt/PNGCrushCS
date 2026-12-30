using System;
using System.Collections.Generic;
using System.Text.Json;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>A corner of a path with the handles of the curves that arrive at it and leave it.</summary>
internal readonly record struct LottieVertex(LottiePoint At, LottiePoint In, LottiePoint Out) {
  /// <summary>A corner between straight lines.</summary>
  public LottieVertex(LottiePoint at) : this(at, at, at) { }

  public bool IsSharp => this.In == this.At && this.Out == this.At;
}

/// <summary>One figure made of cubic curves.</summary>
internal sealed class LottiePath(bool isClosed, List<LottieVertex> vertices) {

  /// <summary>How far a handle reaches so that the curve is nearly a quarter of a circle.</summary>
  public const double Roundness = 0.5519;

  public bool IsClosed { get; } = isClosed;

  public List<LottieVertex> Vertices { get; } = vertices;

  /// <summary>How many curves it has.</summary>
  public int Count => this.IsClosed ? this.Vertices.Count : Math.Max(0, this.Vertices.Count - 1);

  /// <summary>One of its curves.</summary>
  public LottieCurve this[int index] {
    get {
      var (from, to) = (this.Vertices[index], this.Vertices[(index + 1) % this.Vertices.Count]);
      return new(from.At, from.Out, to.In, to.At);
    }
  }

  /// <summary>Reads a figure; null where there is none.</summary>
  /// <param name="element">The figure, or an array with it as the only item.</param>
  /// <param name="isClosed">What old files say beside the figure instead of in it.</param>
  public static LottiePath? Read(JsonElement element, bool? isClosed = null) {
    if (element.ValueKind == JsonValueKind.Array) {
      foreach (var item in element.EnumerateArray())
        return Read(item, isClosed);
      return null;
    }

    if (element.Member("v") is not { ValueKind: JsonValueKind.Array } corners)
      return null;

    var vertices = new List<LottieVertex>(corners.GetArrayLength());
    using var arriving = element.Member("i").Items().GetEnumerator();
    using var leaving = element.Member("o").Items().GetEnumerator();
    foreach (var corner in corners.EnumerateArray()) {
      var at = Point(corner);
      vertices.Add(new(at, arriving.MoveNext() ? at + Point(arriving.Current) : at, leaving.MoveNext() ? at + Point(leaving.Current) : at));
    }

    return new(isClosed ?? element.Member("c").Flag(), vertices);

    static LottiePoint Point(JsonElement value) => value.Numbers() is { Length: >= 2 } numbers ? new(numbers[0], numbers[1]) : default;
  }

  public static LottiePath Lerp(LottiePath from, LottiePath to, double share) {
    if (share == 0)
      return from;

    var vertices = new List<LottieVertex>(from.Vertices.Count);
    for (var i = 0; i < from.Vertices.Count; ++i) {
      var (a, b) = (from.Vertices[i], i < to.Vertices.Count ? to.Vertices[i] : from.Vertices[i]);
      vertices.Add(new(LottiePoint.Lerp(a.At, b.At, share), LottiePoint.Lerp(a.In, b.In, share), LottiePoint.Lerp(a.Out, b.Out, share)));
    }

    return new(from.IsClosed, vertices);
  }

  /// <summary>Adds the figure, cut into straight lines, to an outline.</summary>
  /// <param name="outline">What it is added to.</param>
  /// <param name="transform">Brings it to where the outline is.</param>
  /// <param name="scale">How much larger than there it is seen, which tells how finely it has to be cut.</param>
  public void Flatten(LottieOutline outline, Matrix2D transform, double scale = 1) {
    if (this.Vertices.Count == 0)
      return;

    outline.Begin(this.IsClosed);
    outline.Add(Place(this.Vertices[0].At));
    for (var i = 0; i < this.Count; ++i) {
      var curve = this[i];
      var (a, b, c, d) = (Place(curve.From), Place(curve.First), Place(curve.Second), Place(curve.To));
      var bend = Math.Max((a - b * 2 + c).Length, (b - c * 2 + d).Length) * scale;
      var steps = double.IsFinite(bend) ? Math.Clamp((int)Math.Ceiling(Math.Sqrt(bend * 7.5)), 1, 400) : 1;
      if (a == b && c == d)
        steps = 1;

      for (var k = 1; k < steps; ++k)
        outline.Add(new LottieCurve(a, b, c, d).At((double)k / steps));
      if (i + 1 < this.Vertices.Count)
        outline.Add(d);
    }

    return;

    LottiePoint Place(LottiePoint point) {
      var (x, y) = transform.Apply(point.X, point.Y);
      return new(x, y);
    }
  }
}

/// <summary>A figure that may change its form over time.</summary>
internal sealed class LottiePathProperty {

  private readonly LottiePath? _path;
  private readonly LottieKeyframe<LottiePath>[] _keyframes = [];

  public LottiePathProperty(JsonElement element, LottieContext context, bool? isClosed = null) {
    var value = context.Resolve(element).Member("k");
    if (value.ValueKind == JsonValueKind.Array)
      this._keyframes = LottieTimeline.Read(value, item => LottiePath.Read(item, isClosed));
    else
      this._path = LottiePath.Read(value, isClosed);
  }

  public LottiePath? At(double time) {
    if (this._keyframes.Length == 0)
      return this._path;

    var (keyframe, share) = LottieTimeline.At(this._keyframes, time);
    return LottiePath.Lerp(keyframe.Start, keyframe.End, keyframe.Eases[0].At(share));
  }
}
