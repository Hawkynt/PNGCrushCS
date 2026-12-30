using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Changes the figures that stand before it.</summary>
internal abstract class LottieModifier : LottieItem {
  /// <summary>Changes the figures.</summary>
  /// <param name="shapes">The shapes in the order they are met, from the end of the list, each with the figures it has become so far.</param>
  /// <param name="time">The frame.</param>
  public abstract void Apply(List<List<LottiePath>> shapes, double time);

  protected static void Each(List<List<LottiePath>> shapes, Func<LottiePath, LottiePath> change) {
    foreach (var shape in shapes)
      for (var i = 0; i < shape.Count; ++i)
        shape[i] = change(shape[i]);
  }
}

/// <summary>Leaves only a part of the length of the figures.</summary>
internal sealed class LottieTrim(JsonElement element, LottieContext context) : LottieModifier {

  private readonly LottieProperty _start = LottieProperty.Read(element.Member("s"), context, 0);
  private readonly LottieProperty _end = LottieProperty.Read(element.Member("e"), context, 100);
  private readonly LottieProperty _offset = LottieProperty.Read(element.Member("o"), context, 0);

  /// <summary>Whether the shapes are cut as if they were one after the other instead of each by itself.</summary>
  private readonly bool _isJoined = element.Member("m").Integer(1) == 2;

  public override void Apply(List<List<LottiePath>> shapes, double time) {
    var offset = this._offset.Scalar(time) / 360;
    offset -= Math.Floor(offset);
    var start = Math.Round(Math.Clamp(this._start.Scalar(time) / 100, 0, 1) + offset, 4);
    var end = Math.Round(Math.Clamp(this._end.Scalar(time) / 100, 0, 1) + offset, 4);
    if (start > end)
      (start, end) = (end, start);

    if (start == end) {
      foreach (var shape in shapes)
        shape.Clear();
      return;
    }

    // Moved, the whole is cut all the same: the figures then begin elsewhere, which open ones and dashes show.
    if (start == 0 && end == 1)
      return;

    var measured = shapes.ConvertAll(static shape => shape.ConvertAll(static path => new Measured(path)));
    if (!this._isJoined || shapes.Count < 2) {
      for (var i = 0; i < shapes.Count; ++i)
        _Cut(shapes[i], measured[i], start, end, 0, measured[i].Sum(static path => path.Length));
      return;
    }

    var total = measured.Sum(static shape => shape.Sum(static path => path.Length));
    var before = 0.0;
    for (var i = shapes.Count - 1; i >= 0; --i) {
      _Cut(shapes[i], measured[i], start, end, before, total);
      before += measured[i].Sum(static path => path.Length);
    }
  }

  /// <summary>Keeps of one shape what lies in a part of a length that may be that of several.</summary>
  private static void _Cut(List<LottiePath> shape, List<Measured> paths, double start, double end, double before, double total) {
    shape.Clear();
    foreach (var path in paths) {
      var (from, to) = (start * total - before, end * total - before);
      before += path.Length;

      // What goes beyond the end goes on at the beginning; there a closed figure goes through without an end.
      var isWhole = total == path.Length;
      if (to > total && isWhole && path.Path.IsClosed && from < total) {
        var corners = new List<LottieVertex>();
        path.Take(from, total, corners);
        path.Take(0, to - total, corners);
        Add(corners);
        continue;
      }

      Part(from, to);
      Part(from - total, to - total);

      void Part(double first, double last) {
        if (last <= 0 && !(last == 0 && path.Length == 0) || first >= path.Length)
          return;

        if (first <= 0 && last >= path.Length) {
          shape.Add(path.Path);
          return;
        }

        var corners = new List<LottieVertex>();
        path.Take(Math.Max(0, first), Math.Min(path.Length, last), corners);
        Add(corners);
      }
    }

    return;

    void Add(List<LottieVertex> corners) {
      if (corners.Count > 1)
        shape.Add(new(false, corners));
    }
  }

  private sealed class Measured {

    private readonly double[][] _lengths;

    public Measured(LottiePath path) {
      this.Path = path;
      this._lengths = new double[path.Count][];
      for (var i = 0; i < path.Count; ++i) {
        this._lengths[i] = path[i].Lengths();
        this.Length += this._lengths[i][^1];
      }
    }

    public LottiePath Path { get; }

    public double Length { get; }

    /// <summary>Adds the curves between two distances to a figure.</summary>
    public void Take(double from, double to, List<LottieVertex> corners) {
      var before = 0.0;
      for (var i = 0; i < this._lengths.Length && before < to; ++i) {
        var length = this._lengths[i][^1];
        if (before + length > from) {
          var curve = this.Path[i];
          if (from > before || to < before + length)
            curve = curve.Between(this._lengths[i], from - before, to - before);

          if (corners.Count == 0)
            corners.Add(new(curve.From, curve.From, curve.First));
          else
            corners[^1] = corners[^1] with { Out = curve.First };
          corners.Add(new(curve.To, curve.Second, curve.To));
        }

        before += length;
      }
    }
  }
}

/// <summary>Rounds the corners between straight lines.</summary>
internal sealed class LottieRoundCorners(JsonElement element, LottieContext context) : LottieModifier {

  private readonly LottieProperty _radius = LottieProperty.Read(element.Member("r"), context, 0);

  public override void Apply(List<List<LottiePath>> shapes, double time) {
    if (this._radius.Scalar(time) is > 0 and var radius)
      Each(shapes, path => _Round(path, radius));
  }

  private static LottiePath _Round(LottiePath path, double radius) {
    var corners = path.Vertices;
    var result = new List<LottieVertex>(corners.Count * 2);
    for (var i = 0; i < corners.Count; ++i) {
      var corner = corners[i];
      if (!corner.IsSharp || !path.IsClosed && (i == 0 || i == corners.Count - 1)) {
        result.Add(corner);
        continue;
      }

      var before = Towards(corners[(i + corners.Count - 1) % corners.Count].At);
      var after = Towards(corners[(i + 1) % corners.Count].At);
      result.Add(new(before, before, LottiePoint.Lerp(before, corner.At, LottiePath.Roundness)));
      result.Add(new(after, LottiePoint.Lerp(after, corner.At, LottiePath.Roundness), after));

      LottiePoint Towards(LottiePoint neighbour) {
        var distance = LottiePoint.Distance(corner.At, neighbour);
        return distance > 0 ? LottiePoint.Lerp(corner.At, neighbour, Math.Min(distance / 2, radius) / distance) : corner.At;
      }
    }

    return new(path.IsClosed, result);
  }
}

/// <summary>Pulls the corners to the middle and pushes the curves away from it, or the other way round.</summary>
internal sealed class LottiePucker(JsonElement element, LottieContext context) : LottieModifier {

  private readonly LottieProperty _amount = LottieProperty.Read(element.Member("a"), context, 0);

  public override void Apply(List<List<LottiePath>> shapes, double time) {
    if (this._amount.Scalar(time) / 100 is not 0 and var share)
      Each(shapes, path => {
        var middle = default(LottiePoint);
        foreach (var vertex in path.Vertices)
          middle += vertex.At * (1.0 / path.Vertices.Count);
        return new(path.IsClosed, path.Vertices.ConvertAll(vertex => new LottieVertex(LottiePoint.Lerp(vertex.At, middle, share), LottiePoint.Lerp(vertex.In, middle, -share), LottiePoint.Lerp(vertex.Out, middle, -share))));
      });
  }
}

/// <summary>Lays the figures in zigzags or waves.</summary>
internal sealed class LottieZigZag(JsonElement element, LottieContext context) : LottieModifier {

  private const int _MaximumRidges = 1000;
  private const int _MaximumCorners = 1 << 20;

  private readonly LottieProperty _size = LottieProperty.Read(element.Member("s"), context, 0);
  private readonly LottieProperty _ridges = LottieProperty.Read(element.Member("r"), context, 0);
  private readonly LottieProperty _kind = LottieProperty.Read(element.Member("pt"), context, 1);

  public override void Apply(List<List<LottiePath>> shapes, double time) {
    var ridges = (int)Math.Clamp(Math.Round(this._ridges.Scalar(time)), 0, _MaximumRidges);
    if (this._size.Scalar(time) is not 0 and var size)
      Each(shapes, path => (long)path.Count * (ridges + 1) <= _MaximumCorners ? _Bend(path, size, ridges, this._kind.Scalar(time) == 2) : throw new InvalidDataException("A zigzag has more corners than can be drawn."));
  }

  private static LottiePath _Bend(LottiePath path, double size, int ridges, bool isSmooth) {
    var corners = path.Vertices;
    var result = new List<LottieVertex>();
    if (path.Count == 0)
      return new(path.IsClosed, result);

    var side = -1.0;
    Corner(0);
    for (var i = 0; i < path.Count; ++i) {
      var curve = path[i].WithHandles;
      side = -side;
      var reach = isSmooth ? LottiePoint.Distance(curve.From, curve.To) / ((ridges + 1) * 2) : 0;
      for (var k = 1; k <= ridges; ++k) {
        var t = k / (ridges + 1.0);
        Add(curve.At(t), curve.Slope(t), reach, reach);
        side = -side;
      }

      Corner((i + 1) % corners.Count);
    }

    return new(path.IsClosed, result);

    void Corner(int index) {
      var (before, at, after) = (corners[(index + corners.Count - 1) % corners.Count].At, corners[index].At, corners[(index + 1) % corners.Count].At);
      Add(at, after - before, isSmooth ? LottiePoint.Distance(at, before) / ((ridges + 1) * 2) : 0, isSmooth ? LottiePoint.Distance(at, after) / ((ridges + 1) * 2) : 0);
    }

    void Add(LottiePoint at, LottiePoint along, double arriving, double leaving) {
      along = along.Length > 0 ? along * (1 / along.Length) : new(1, 0);
      at += new LottiePoint(along.Y, -along.X) * (side * size);
      result.Add(new(at, at - along * arriving, at + along * leaving));
    }
  }
}
