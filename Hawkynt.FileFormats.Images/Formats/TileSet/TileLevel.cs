using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.TileSet;

/// <summary>One small picture of a level, with the scale a coverage gives its samples.</summary>
internal readonly record struct Tile(long Column, long Row, byte[] Data, double Scale = 1, double Offset = 0);

/// <summary>The coverage a level belongs to: its samples are measurements and no colours.</summary>
internal sealed record TileCoverage(bool IsFloat, double Scale, double Offset, double? NullSample);

/// <summary>One size of a map: a grid of tiles, and the part of it that is the picture.</summary>
/// <remarks>Places are counted in pixels from the upper left corner of the grid.</remarks>
public sealed class TileLevel {

  /// <summary>The most pixels that are drawn at once.</summary>
  public const long MaximumPixels = 1L << 28;

  private const long _AlwaysPlausible = 1L << 24;

  /// <summary>A picture of this many times the area of its tiles is mostly nothing.</summary>
  private const int _MostlyEmpty = 64;

  /// <summary>The number of the level; higher ones are finer.</summary>
  public int Zoom { get; }

  /// <summary>The width of a tile.</summary>
  public int TileWidth { get; }

  /// <summary>The height of a tile.</summary>
  public int TileHeight { get; }

  /// <summary>Where the picture begins, from the left edge of the grid.</summary>
  public long Left { get; }

  /// <summary>Where the picture begins, from the upper edge of the grid.</summary>
  public long Top { get; }

  /// <summary>The width of the picture.</summary>
  public long Width { get; }

  /// <summary>The height of the picture.</summary>
  public long Height { get; }

  /// <summary>How many tiles there are.</summary>
  public int TileCount => this.Tiles.Count;

  /// <summary>Whether the level is one of the pictures of the file: not too large, and not mostly without tiles.</summary>
  public bool IsPicture { get; }

  internal IReadOnlyList<Tile> Tiles { get; }

  internal TileCoverage? Coverage { get; }

  /// <summary>Whether the samples of a coverage are the values, so that they are drawn as they are.</summary>
  internal bool IsPlain { get; }

  /// <summary>Whether the picture of a coverage may have places without data.</summary>
  internal bool HasGaps { get; }

  /// <param name="zoom">The number of the level.</param>
  /// <param name="tileWidth">The width of a tile.</param>
  /// <param name="tileHeight">The height of a tile.</param>
  /// <param name="tiles">At least one tile; of several at one place the first counts.</param>
  /// <param name="bounds">The stated place of the picture in pixels, or <c>null</c> for all tiles.</param>
  /// <param name="coverage">What the samples are, where they are no colours.</param>
  internal TileLevel(int zoom, int tileWidth, int tileHeight, IEnumerable<Tile> tiles, (double Left, double Top, double Width, double Height)? bounds, TileCoverage? coverage = null) {
    (this.Zoom, this.TileWidth, this.TileHeight, this.Coverage) = (zoom, tileWidth, tileHeight, coverage);
    this.Tiles = [.. tiles.DistinctBy(static t => (t.Column, t.Row))];

    var left = this.Tiles.Min(static t => t.Column) * tileWidth;
    var top = this.Tiles.Min(static t => t.Row) * tileHeight;
    var right = (this.Tiles.Max(static t => t.Column) + 1) * tileWidth;
    var bottom = (this.Tiles.Max(static t => t.Row) + 1) * tileHeight;
    if (bounds is { } stated && _Round(stated.Left) is { } x && _Round(stated.Top) is { } y && _Round(stated.Width) is { } width && _Round(stated.Height) is { } height) {
      var (x0, y0, x1, y1) = (Math.Max(0, x), Math.Max(0, y), x + Math.Max(1, width), y + Math.Max(1, height));
      var (innerX0, innerY0, innerX1, innerY1) = (Math.Max(left, x0), Math.Max(top, y0), Math.Min(right, x1), Math.Min(bottom, y1));
      if (innerX0 < innerX1 && innerY0 < innerY1)
        // Many a file states the whole world for a few tiles of it.
        (left, top, right, bottom) = this._IsPlausible(x1 - x0, y1 - y0) ? (x0, y0, x1, y1) : (innerX0, innerY0, innerX1, innerY1);
    }

    (this.Left, this.Top, this.Width, this.Height) = (left, top, right - left, bottom - top);
    this.IsPicture = this._IsPlausible(this.Width, this.Height);

    if (coverage == null)
      return;

    this.IsPlain = coverage is { IsFloat: false, Scale: 1, Offset: 0 } && this.Tiles.All(static t => t is { Scale: 1, Offset: 0 });
    var places = ((right - 1) / tileWidth - left / tileWidth + 1) * (double)((bottom - 1) / tileHeight - top / tileHeight + 1);
    this.HasGaps = coverage.IsFloat || coverage.NullSample != null
      || this.Tiles.Count(t => t.Column >= left / tileWidth && t.Column <= (right - 1) / tileWidth && t.Row >= top / tileHeight && t.Row <= (bottom - 1) / tileHeight) < places;
  }

  /// <summary>Whether a picture of this size is neither too large nor mostly nothing.</summary>
  private bool _IsPlausible(long width, long height)
    => width <= MaximumPixels && height <= MaximumPixels && width * height is var pixels && pixels <= MaximumPixels
      && (pixels <= _AlwaysPlausible || pixels / _MostlyEmpty <= (double)this.Tiles.Count * this.TileWidth * this.TileHeight);

  private static long? _Round(double pixels) => Math.Floor(0.5 + pixels) is var whole && Math.Abs(whole) < 1L << 52 ? (long)whole : null;
}
