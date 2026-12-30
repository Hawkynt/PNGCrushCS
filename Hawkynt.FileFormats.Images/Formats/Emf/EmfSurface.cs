using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>How a new clip area joins the one in force, with the numbers EMF+ gives the ways.</summary>
internal enum EmfCombineMode { Replace = 0, Intersect = 1, Union = 2, Xor = 3, Exclude = 4, Complement = 5 }

/// <summary>The picture a metafile is played onto, and how much work the file may still cause.</summary>
/// <remarks>
/// A clip area is a mask over the whole surface, where none at all stands for everything. Metafiles
/// inside a metafile draw on the same surface and use up the same allowance, so nesting them does
/// not multiply what a small file can ask for.
/// </remarks>
/// <param name="outer">Where the picture is for use in another, the surface that one is drawn on.</param>
internal sealed class EmfSurface(int width, int height, Rgba32 background, EmfSurface? outer = null) {

  /// <summary>How deep metafiles may lie inside metafiles.</summary>
  public const int MaximumDepth = 8;

  private const long _MaximumRecords = 4_000_000;
  private const long _MaximumWork = 1L << 33;

  private readonly VectorCanvas _canvas = new(width, height, background);
  private readonly _Allowance _used = outer?._used ?? new();

  public int Width => width;
  public int Height => height;

  /// <summary>The faces text was drawn with so far.</summary>
  public EmfFaces Faces { get; } = outer?.Faces ?? new();

  public RawImage ToRawImage() => this._canvas.ToRawImage();

  private sealed class _Allowance {
    public long Records;
    public long Work;
  }

  /// <summary>Counts one more record.</summary>
  public void CountRecord() {
    if (++this._used.Records > _MaximumRecords)
      throw new InvalidDataException($"The metafile plays more than {_MaximumRecords} records.");
  }

  /// <summary>Counts work in pixels looked at.</summary>
  public void CountWork(long pixels) {
    this._used.Work += pixels;
    if (this._used.Work > _MaximumWork)
      throw new InvalidDataException("The metafile takes more drawing than any picture needs.");
  }

  public void Fill(VectorPath path, FillRule rule, VectorPaint paint, VectorMask? clip) {
    if (path.IsEmpty)
      return;

    this.CountWork(this._WorkOf(path));
    this._canvas.Fill(path, rule, paint, null, clip);
  }

  /// <summary>What filling a path takes: its pixels, and in each row a look at every edge.</summary>
  private long _WorkOf(VectorPath path) {
    if (path.Bounds is not { } box)
      return 0;

    var edges = 0L;
    foreach (var (xs, _, _) in path.SubPaths)
      edges += xs.Length;

    return (long)((Math.Clamp(box.MaxX - box.MinX, 1, width) + 4 * edges) * Math.Clamp(box.MaxY - box.MinY, 1, height));
  }

  public VectorMask MaskOf(VectorPath path, FillRule rule) {
    this.CountWork((long)width * height + this._WorkOf(path));
    return this._canvas.MaskOf(path, rule);
  }

  /// <summary>An area nothing lies in.</summary>
  public VectorMask Nothing() {
    this.CountWork((long)width * height);
    return new(width, height);
  }

  /// <summary>Joins two areas.</summary>
  public VectorMask? Combine(VectorMask? old, VectorMask? added, EmfCombineMode mode) {
    switch (mode) {
      case EmfCombineMode.Replace:
        return added;
      case EmfCombineMode.Intersect when old == null || added == null:
        return old ?? added;
      case EmfCombineMode.Union when old == null || added == null:
        return null;
    }

    this.CountWork((long)width * height);
    var result = new VectorMask(width, height);
    var target = result.Coverage;
    for (var i = 0; i < target.Length; ++i) {
      int a = old?.Coverage[i] ?? 255, b = added?.Coverage[i] ?? 255;
      target[i] = (byte)(mode switch {
        EmfCombineMode.Intersect => a * b / 255,
        EmfCombineMode.Union => a + b - a * b / 255,
        EmfCombineMode.Xor => a + b - 2 * a * b / 255,
        EmfCombineMode.Exclude => a * (255 - b) / 255,
        EmfCombineMode.Complement => b * (255 - a) / 255,
        _ => throw new InvalidDataException($"The metafile joins clip areas in way {(int)mode}, which does not exist.")
      });
    }

    return result;
  }

  /// <summary>The same area some pixels further on.</summary>
  public VectorMask? Move(VectorMask? area, double dx, double dy) {
    var (right, down) = (Math.Round(dx), Math.Round(dy));
    if (area == null || right == 0 && down == 0)
      return area;

    var result = this.Nothing();
    if (Math.Abs(right) >= width || Math.Abs(down) >= height)
      return result;

    var (x, y) = ((int)right, (int)down);
    var count = width - Math.Abs(x);
    for (var row = Math.Max(0, y); row < Math.Min(height, height + y); ++row)
      area.Coverage.AsSpan((row - y) * width + Math.Max(0, -x), count).CopyTo(result.Coverage.AsSpan(row * width + Math.Max(0, x)));

    return result;
  }
}
