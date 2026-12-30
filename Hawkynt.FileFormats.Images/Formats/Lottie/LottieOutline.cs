using System;
using System.Collections.Generic;

namespace FileFormat.Lottie;

/// <summary>Figures made of straight lines.</summary>
internal sealed class LottieOutline {

  /// <summary>Outlines longer than this come from damaged or malicious files.</summary>
  private const int _MaximumPoints = 1 << 21;

  private readonly List<(int First, bool IsClosed)> _figures = [];

  public List<LottiePoint> Points { get; } = [];

  public int Count => this._figures.Count;

  /// <summary>One of the figures.</summary>
  public (int First, int Count, bool IsClosed) this[int index] {
    get {
      var (first, isClosed) = this._figures[index];
      return (first, (index + 1 < this._figures.Count ? this._figures[index + 1].First : this.Points.Count) - first, isClosed);
    }
  }

  public void Begin(bool isClosed) => this._figures.Add((this.Points.Count, isClosed));

  public void Add(LottiePoint point) {
    if (this.Points.Count >= _MaximumPoints)
      throw new System.IO.InvalidDataException("The animation has more lines in one shape than can be drawn.");
    if (double.IsFinite(point.X) && double.IsFinite(point.Y))
      this.Points.Add(new(Math.Clamp(point.X, -1e7, 1e7), Math.Clamp(point.Y, -1e7, 1e7)));
  }

  public static LottieOutline Rectangle(double width, double height, FileFormat.Core.Vector.Matrix2D transform) {
    var result = new LottieOutline();
    result.Begin(true);
    foreach (var (x, y) in ((double, double)[])[(0, 0), (width, 0), (width, height), (0, height)]) {
      var (atX, atY) = transform.Apply(x, y);
      result.Add(new(atX, atY));
    }

    return result;
  }
}
