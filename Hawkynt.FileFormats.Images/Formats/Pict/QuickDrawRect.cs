using System;

namespace FileFormat.Pict;

/// <summary>A rectangle as QuickDraw stores it; the bottom row and the right column are outside.</summary>
internal readonly record struct QuickDrawRect(int Top, int Left, int Bottom, int Right) {
  public int Width => this.Right - this.Left;
  public int Height => this.Bottom - this.Top;
  public bool IsEmpty => this.Width <= 0 || this.Height <= 0;

  public QuickDrawRect Intersect(QuickDrawRect other)
    => new(Math.Max(this.Top, other.Top), Math.Max(this.Left, other.Left), Math.Min(this.Bottom, other.Bottom), Math.Min(this.Right, other.Right));

  public bool Contains(QuickDrawRect other) => this.Intersect(other) == other;
}
