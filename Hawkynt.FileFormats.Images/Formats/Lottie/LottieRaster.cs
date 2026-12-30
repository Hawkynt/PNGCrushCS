using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>Receives how much of the dots of a part of a row is covered.</summary>
/// <param name="y">The row.</param>
/// <param name="left">The first dot.</param>
/// <param name="coverage">How much of each dot is covered, from 0 to 1.</param>
internal delegate void LottieRowSink(int y, int left, ReadOnlySpan<float> coverage);

/// <summary>Finds which dots an outline covers, and how much of each.</summary>
/// <remarks>Each row is cut into thin slices. Along a slice the covered length is exact, across it goes by the middle of the slice.</remarks>
internal static class LottieRaster {

  private const int _Slices = 16;

  /// <summary>What no outline of a real animation comes near.</summary>
  private const long _MaximumWork = 150_000_000;

  private struct Edge {
    public double Top, Bottom, X, Slope;
    public int Direction;
  }

  /// <summary>Goes over the rows an outline covers.</summary>
  /// <returns>About how much work it was.</returns>
  public static long Cover(LottieOutline outline, FillRule rule, LottieBox clip, LottieRowSink sink) {
    if (clip.IsEmpty)
      return 0;

    // Slices are counted from the upper edge of the clipping box.
    var edges = new List<Edge>(outline.Points.Count);
    var last = clip.Height * _Slices;
    var (left, right) = (double.PositiveInfinity, double.NegativeInfinity);
    for (var i = 0; i < outline.Count; ++i) {
      var (first, count, _) = outline[i];
      for (var k = 0; k < count; ++k) {
        var (from, to) = (outline.Points[first + k], outline.Points[first + (k + 1) % count]);
        (left, right) = (Math.Min(left, from.X), Math.Max(right, from.X));
        var direction = 1;
        if (from.Y > to.Y)
          (from, to, direction) = (to, from, -1);
        var (top, bottom) = ((from.Y - clip.Top) * _Slices - 0.5, (to.Y - clip.Top) * _Slices - 0.5);
        if (bottom <= 0 || top > last - 1 || Math.Ceiling(top) >= bottom)
          continue;

        var slope = (to.X - from.X) / (bottom - top);
        edges.Add(new() { Top = top, Bottom = bottom, X = from.X - clip.Left - top * slope, Slope = slope, Direction = direction });
      }
    }

    if (edges.Count == 0 || right <= clip.Left || left >= clip.Right)
      return outline.Points.Count;

    edges.Sort(static (a, b) => a.Top.CompareTo(b.Top));
    var width = clip.Width;
    var row = new float[width + 2];
    var active = new List<(int Edge, double X)>();
    var (next, work) = (0, (long)outline.Points.Count);
    var slice = (int)Math.Max(0, Math.Ceiling(edges[0].Top));
    var (rowFirst, rowLast) = (width, -1);
    for (; slice < last && (next < edges.Count || active.Count > 0); ++slice) {
      while (next < edges.Count && edges[next].Top <= slice)
        active.Add((next++, 0));

      // They stay nearly in order from slice to slice. Where many come at once or cross each other they are sorted anew.
      var kept = 0;
      var moves = active.Count * 8L;
      for (var i = 0; i < active.Count; ++i) {
        var index = active[i].Edge;
        var edge = edges[index];
        if (edge.Bottom <= slice)
          continue;

        var x = edge.X + edge.Slope * slice;
        var at = kept++;
        for (; at > 0 && moves > 0 && active[at - 1].X > x; --at, --moves)
          active[at] = active[at - 1];
        active[at] = (index, x);
      }

      active.RemoveRange(kept, active.Count - kept);
      if (moves <= 0) {
        active.Sort(static (a, b) => a.X.CompareTo(b.X));
        work += kept * 16L;
      }

      if ((work += kept) > _MaximumWork)
        throw new InvalidDataException("A shape of the animation has more lines than can be drawn.");

      var (winding, start) = (0, 0.0);
      foreach (var (index, x) in active) {
        var before = winding;
        winding += edges[index].Direction;
        var (wasInside, isInside) = rule == FillRule.EvenOdd ? ((before & 1) != 0, (winding & 1) != 0) : (before != 0, winding != 0);
        if (isInside && !wasInside)
          start = x;
        else if (wasInside && !isInside)
          Span(start, x);
      }

      if ((slice + 1) % _Slices == 0)
        Flush(slice / _Slices);
    }

    if (slice % _Slices != 0)
      Flush(slice / _Slices);
    return work;

    // The row holds by how much the covered share changes from one dot to the next.
    void Span(double from, double to) {
      (from, to) = (Math.Clamp(from, 0, width), Math.Clamp(to, 0, width));
      if (to <= from)
        return;

      var (first, end) = ((int)from, (int)to);
      Step(first, from - first, 1);
      Step(end, to - end, -1);
      (rowFirst, rowLast) = (Math.Min(rowFirst, first), Math.Max(rowLast, Math.Min(end, width - 1)));
    }

    void Step(int at, double share, float sign) {
      row[at] += sign * (float)(1 - share) / _Slices;
      row[at + 1] += sign * (float)share / _Slices;
    }

    void Flush(int y) {
      if (rowLast >= rowFirst) {
        var sum = 0f;
        for (var i = rowFirst; i <= rowLast; ++i) {
          sum += row[i];

          // What rounding leaves over or takes away must not show.
          row[i] = sum > 0.9999f ? 1 : sum < 0.0001f ? 0 : sum;
        }

        sink(clip.Top + y, clip.Left + rowFirst, row.AsSpan(rowFirst, rowLast - rowFirst + 1));
        work += rowLast - rowFirst + 1;
      }

      Array.Clear(row);
      (rowFirst, rowLast) = (width, -1);
    }
  }
}

/// <summary>A box of whole dots; the right and lower edges lie outside.</summary>
internal readonly record struct LottieBox(int Left, int Top, int Right, int Bottom) {

  public int Width => this.Right - this.Left;
  public int Height => this.Bottom - this.Top;
  public bool IsEmpty => this.Right <= this.Left || this.Bottom <= this.Top;

  public LottieBox And(LottieBox other) => new(Math.Max(this.Left, other.Left), Math.Max(this.Top, other.Top), Math.Min(this.Right, other.Right), Math.Min(this.Bottom, other.Bottom));

  /// <summary>The smallest box around both.</summary>
  public LottieBox Around(LottieBox other) => this.IsEmpty ? other : other.IsEmpty ? this : new(Math.Min(this.Left, other.Left), Math.Min(this.Top, other.Top), Math.Max(this.Right, other.Right), Math.Max(this.Bottom, other.Bottom));

  public LottieBox Grown(int by) => new(this.Left - by, this.Top - by, this.Right + by, this.Bottom + by);
}
