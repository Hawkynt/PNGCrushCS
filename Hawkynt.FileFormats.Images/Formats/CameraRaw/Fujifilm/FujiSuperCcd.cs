using System;
using System.Threading.Tasks;

namespace FileFormat.CameraRaw;

/// <summary>Turns Fujifilm's 45-degree SuperCCD layout upright.</summary>
/// <remarks>
/// A SuperCCD's photosites sit on a grid turned 45 degrees, and the camera stores them as they are read
/// out: each stored row zig-zags along one diagonal. Stored position (row, col) of the picture area is
/// the point (r, c) of an upright, diamond-shaped grid:
/// <code>
///   layout 0:  r = w - 1 + row - col / 2,   c = row + (col + 1) / 2      (two samples per diagonal step)
///   layout 1:  r = w - 1 - col + row / 2,   c = col + (row + 1) / 2      (two rows per diagonal step)
/// </code>
/// with w the <see cref="CameraRawSensor.FujiLayoutWidth"/> and integer halves. Every point inside the
/// diamond is exactly one stored sample, so the colour filter, which is an ordinary Bayer pattern on
/// the upright grid, repeats on the stored one too — every four samples by two rows (layout 0) or two
/// by four (layout 1) — and the mosaic can be interpolated where it is stored.
/// <para/>
/// The upright picture is then read off the diamond along its edges: an output pixel steps √½ along
/// both diagonals from the diamond's left corner at row w − 1, so the result is (w − 1)/√½ wide and
/// (h − w + 1)/√½ high, where h is the height of the upright grid, and every output pixel is a bilinear blend of the four grid points around it — the
/// same sampling LibRaw's <c>fuji_rotate</c> does, on the same grid. Grid points outside the stored
/// area (the diamond's corners) count as black, as they do there.
/// <para/>
/// Sourcing: rung 1, the mapping and the sampling as LibRaw's <c>raw2image</c> and <c>fuji_rotate</c>
/// state them (LGPL-2.1 or CDDL-1.0) — see THIRD-PARTY-NOTICE.Fujifilm.txt.
/// </remarks>
internal static class FujiSuperCcd {

  private static readonly double _Step = Math.Sqrt(0.5);

  /// <summary>Rotates an interpolated linear RGB picture stored in the diagonal layout.</summary>
  /// <param name="rgb">Three floats per pixel, row-major, in the stored (diagonal) layout.</param>
  /// <param name="width">Stored width.</param>
  /// <param name="height">Stored height.</param>
  /// <param name="layoutWidth">The sensor's <see cref="CameraRawSensor.FujiLayoutWidth"/>.</param>
  internal static (float[] Rgb, int Width, int Height) Rotate(float[] rgb, int width, int height, int layoutWidth) {
    ArgumentNullException.ThrowIfNull(rgb);
    var (gridWidth, gridHeight, layout) = _Grid(width, height, layoutWidth);
    var (wide, high) = OutputSize(width, height, layoutWidth);
    var fujiWidth = layoutWidth;
    var edge = layoutWidth - 1;

    var result = new float[wide * high * 3];
    Parallel.For(0, high, row => {
      Span<float> pixel = stackalloc float[3];
      for (var col = 0; col < wide; ++col) {
        var r = (float)(edge + (row - col) * _Step);
        var c = (float)((row + col) * _Step);
        if (r < 0 || c < 0)
          continue;

        var ur = (int)r;
        var uc = (int)c;
        if (ur > gridHeight - 2 || uc > gridWidth - 2)
          continue;

        var fr = r - ur;
        var fc = c - uc;
        pixel.Clear();
        _Accumulate(pixel, rgb, width, height, layout, fujiWidth, ur, uc, (1 - fc) * (1 - fr));
        _Accumulate(pixel, rgb, width, height, layout, fujiWidth, ur, uc + 1, fc * (1 - fr));
        _Accumulate(pixel, rgb, width, height, layout, fujiWidth, ur + 1, uc, (1 - fc) * fr);
        _Accumulate(pixel, rgb, width, height, layout, fujiWidth, ur + 1, uc + 1, fc * fr);

        var at = (row * wide + col) * 3;
        result[at] = pixel[0];
        result[at + 1] = pixel[1];
        result[at + 2] = pixel[2];
      }
    });

    return (result, wide, high);
  }

  /// <summary>The size <see cref="Rotate"/> produces for a stored geometry.</summary>
  internal static (int Width, int Height) OutputSize(int width, int height, int layoutWidth) {
    var (_, gridHeight, _) = _Grid(width, height, layoutWidth);
    var edge = layoutWidth - 1;
    var wide = (int)(edge / _Step);
    var high = (int)((gridHeight - edge) / _Step);
    if (wide <= 0 || high <= 0)
      throw new ArgumentException("The SuperCCD layout width does not fit the stored picture.", nameof(layoutWidth));

    return (wide, high);
  }

  /// <summary>
  /// The colour filter over the stored picture area, as a cell of the stored grid: 4×2 for layout 0,
  /// 2×4 for layout 1, row-major, origin at the picture area's top-left corner.
  /// </summary>
  /// <param name="width">Stored width of the picture area.</param>
  /// <param name="height">Stored height of the picture area.</param>
  /// <param name="layoutWidth">The layout width.</param>
  /// <param name="upright">The Bayer pattern on the upright grid, 2×2 row-major.</param>
  internal static (byte[] Pattern, int CellWidth, int CellHeight) StoredPattern(int width, int height, int layoutWidth, ReadOnlySpan<byte> upright) {
    var (_, _, layout) = _Grid(width, height, layoutWidth);
    var (cellWidth, cellHeight) = layout == 0 ? (4, 2) : (2, 4);
    var pattern = new byte[cellWidth * cellHeight];
    for (var row = 0; row < cellHeight; ++row)
      for (var col = 0; col < cellWidth; ++col) {
        var (r, c) = _ToGrid(row, col, layout, layoutWidth);
        pattern[row * cellWidth + col] = upright[(r & 1) * 2 + (c & 1)];
      }

    return (pattern, cellWidth, cellHeight);
  }

  /// <summary>The Bayer pattern LibRaw lays over the upright grid: G B / R G for an even layout width, R G / G B for an odd one.</summary>
  internal static byte[] UprightPattern(int layoutWidth) => (layoutWidth & 1) != 0 ? [0, 1, 1, 2] : [1, 2, 0, 1];

  /// <summary>
  /// The upright grid's size and which layout the stored picture uses. Layout 0 packs two samples per
  /// diagonal step, so its picture is twice the layout width; layout 1 is as wide as the layout width.
  /// </summary>
  private static (int GridWidth, int GridHeight, int Layout) _Grid(int width, int height, int layoutWidth) {
    if (layoutWidth <= 0 || width <= 0 || height <= 0)
      throw new ArgumentException("A SuperCCD layout needs a positive width and picture size.", nameof(layoutWidth));

    var layout = layoutWidth * 2 <= width ? 0 : 1;
    var gridWidth = (height >> layout) + layoutWidth;
    return (gridWidth, gridWidth - 1, layout);
  }

  private static (int R, int C) _ToGrid(int row, int col, int layout, int fujiWidth)
    => layout == 1
      ? (fujiWidth - 1 - col + (row >> 1), col + ((row + 1) >> 1))
      : (fujiWidth - 1 + row - (col >> 1), row + ((col + 1) >> 1));

  /// <summary>Adds one upright grid point, found back in the stored picture, with its weight.</summary>
  private static void _Accumulate(Span<float> pixel, float[] rgb, int width, int height, int layout, int fujiWidth, int r, int c, float weight) {
    int row, col;
    if (layout == 1) {
      row = r + c - fujiWidth + 1;
      col = c - ((row + 1) >> 1);
    } else {
      row = (r + c - fujiWidth + 1) >> 1;
      col = c - r + fujiWidth - 1;
    }

    if ((uint)row >= (uint)height || (uint)col >= (uint)width)
      return;

    var at = (row * width + col) * 3;
    pixel[0] += rgb[at] * weight;
    pixel[1] += rgb[at + 1] * weight;
    pixel[2] += rgb[at + 2] * weight;
  }
}
