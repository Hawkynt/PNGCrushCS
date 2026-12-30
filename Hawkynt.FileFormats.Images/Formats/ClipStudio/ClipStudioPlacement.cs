using System;
using System.IO;
using System.Linq;

namespace FileFormat.ClipStudio;

/// <summary>Where the corners of a picture that was put into the document lie.</summary>
internal sealed class ClipStudioPlacement {

  private const int _CornersAt = 120;

  private readonly (double X, double Y)[] _corners = new (double, double)[4]; // of the upper row, then of the lower one
  private readonly double[]? _toPicture;

  /// <summary>The number of the picture itself in all its sizes.</summary>
  public long Picture { get; }
  public int Width { get; }
  public int Height { get; }

  public ClipStudioPlacement(ReadOnlySpan<byte> data, long picture) {
    this.Picture = picture;
    var (width, height) = (ClipStudioRamp.ReadNumber(data, 32), ClipStudioRamp.ReadNumber(data, 36));
    if (width is 0 or > 1 << 20 || height is 0 or > 1 << 20)
      throw new InvalidDataException($"A picture of {width} by {height} pixels cannot have been put into the document.");

    (this.Width, this.Height) = ((int)width, (int)height);
    for (var i = 0; i < this._corners.Length; ++i)
      this._corners[i] = (ClipStudioRamp.ReadReal(data, _CornersAt + 16 * i), ClipStudioRamp.ReadReal(data, _CornersAt + 16 * i + 8));

    this._toPicture = _Solve(this._corners, [(0, 0), (width, 0), (0, height), (width, height)]);
  }

  /// <summary>How much larger the picture is shown than it is.</summary>
  public double Scale => Math.Max(_Distance(this._corners[0], this._corners[1]) / this.Width, _Distance(this._corners[0], this._corners[2]) / this.Height);

  private static double _Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

  /// <summary>Whether the picture touches a region that is given in the pixels of the layer.</summary>
  public bool Touches(double left, double top, int width, int height)
    => this._toPicture != null
       && this._corners.Max(static c => c.X) > left && this._corners.Min(static c => c.X) < left + width
       && this._corners.Max(static c => c.Y) > top && this._corners.Min(static c => c.Y) < top + height;

  /// <summary>Draws the picture, or a smaller copy of it, into a region that is given in the pixels of the layer.</summary>
  /// <remarks>Between pixels it mixes the four nearest; its edges are hard.</remarks>
  public byte[] Draw(byte[] pixels, int pictureWidth, int pictureHeight, double left, double top, int width, int height) {
    var result = new byte[4 * width * height];
    if (this._toPicture is not { } m)
      return result;

    var (scaleX, scaleY) = ((double)pictureWidth / this.Width, (double)pictureHeight / this.Height);
    Span<double> sum = stackalloc double[4];
    for (int y = 0, at = 0; y < height; ++y)
      for (var x = 0; x < width; ++x, at += 4) {
        var (cx, cy) = (left + x + 0.5, top + y + 0.5);
        var depth = m[6] * cx + m[7] * cy + 1;
        if (Math.Abs(depth) < 1e-12)
          continue;

        var sx = (m[0] * cx + m[1] * cy + m[2]) / depth * scaleX - 0.5;
        var sy = (m[3] * cx + m[4] * cy + m[5]) / depth * scaleY - 0.5;
        if (!(sx >= -0.5 && sy >= -0.5 && sx < pictureWidth - 0.5 && sy < pictureHeight - 0.5))
          continue;

        var (x0, y0) = ((int)Math.Floor(sx), (int)Math.Floor(sy));
        var (fx, fy) = (sx - x0, sy - y0);
        sum.Clear();
        _Add(sum, x0, y0, (1 - fx) * (1 - fy));
        _Add(sum, x0 + 1, y0, fx * (1 - fy));
        _Add(sum, x0, y0 + 1, (1 - fx) * fy);
        _Add(sum, x0 + 1, y0 + 1, fx * fy);
        if (sum[3] <= 0)
          continue;

        for (var c = 0; c < 3; ++c)
          result[at + c] = _ToByte(sum[c] / sum[3]);
        result[at + 3] = _ToByte(sum[3]);
      }

    return result;

    void _Add(Span<double> target, int x, int y, double weight) {
      var source = 4 * (Math.Clamp(y, 0, pictureHeight - 1) * pictureWidth + Math.Clamp(x, 0, pictureWidth - 1));
      var alpha = pixels[source + 3] * weight;
      for (var c = 0; c < 3; ++c)
        target[c] += pixels[source + c] * alpha;
      target[3] += alpha;
    }

    static byte _ToByte(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
  }

  /// <summary>Finds the projection that takes four points to four others: eight equations, solved by elimination.</summary>
  private static double[]? _Solve((double X, double Y)[] from, (double X, double Y)[] to) {
    var rows = new double[8][];
    for (var i = 0; i < 4; ++i) {
      var ((x, y), (u, v)) = (from[i], to[i]);
      rows[2 * i] = [x, y, 1, 0, 0, 0, -u * x, -u * y, u];
      rows[2 * i + 1] = [0, 0, 0, x, y, 1, -v * x, -v * y, v];
    }

    for (var column = 0; column < 8; ++column) {
      var pivot = column;
      for (var row = column + 1; row < 8; ++row)
        if (Math.Abs(rows[row][column]) > Math.Abs(rows[pivot][column]))
          pivot = row;
      if (!(Math.Abs(rows[pivot][column]) >= 1e-12))
        return null;

      (rows[column], rows[pivot]) = (rows[pivot], rows[column]);
      for (var row = 0; row < 8; ++row) {
        if (row == column)
          continue;

        var factor = rows[row][column] / rows[column][column];
        for (var i = column; i < 9; ++i)
          rows[row][i] -= factor * rows[column][i];
      }
    }

    return [.. rows.Select(static (row, i) => row[8] / row[i])];
  }
}
