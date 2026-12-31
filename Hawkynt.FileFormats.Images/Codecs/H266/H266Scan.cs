using System.Collections.Generic;

namespace FileFormat.Codecs.H266;

/// <summary>The up-right diagonal scans (clause 6.5.2).</summary>
internal sealed class H266Scan {

  private static readonly H266Scan[] _DIAGONALS = _Build();

  internal readonly byte[] X;
  internal readonly byte[] Y;

  private H266Scan(int width, int height) {
    var x = new List<byte>();
    var y = new List<byte>();
    for (var diagonal = 0; diagonal < width + height - 1; ++diagonal)
    for (var column = 0; column < width; ++column) {
      var row = diagonal - column;
      if (row < 0 || row >= height)
        continue;

      x.Add((byte)column);
      y.Add((byte)row);
    }

    this.X = [.. x];
    this.Y = [.. y];
  }

  private static H266Scan[] _Build() {
    var result = new H266Scan[25];
    for (var i = 0; i < 25; ++i)
      result[i] = new(1 << (i / 5), 1 << (i % 5));

    return result;
  }

  internal static H266Scan Diagonal(int log2Width, int log2Height) => _DIAGONALS[log2Width * 5 + log2Height];

  /// <summary>The place of a position in the scan of a block.</summary>
  internal static int Index(int x, int y, int width, int height) {
    var diagonal = x + y;
    var cut = diagonal > width ? diagonal - width : 0;
    var first = diagonal >= height ? diagonal - height + 1 : 0;
    return ((diagonal * (diagonal + 1) - cut * (cut + 1) - first * (first + 1)) >> 1) + x;
  }
}
