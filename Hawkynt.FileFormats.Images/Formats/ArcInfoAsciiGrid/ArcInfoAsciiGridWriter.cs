using System;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.ArcInfoAsciiGrid;

/// <summary>Writes Arc/Info ASCII grids.</summary>
public static class ArcInfoAsciiGridWriter {

  /// <summary>Writes a grid: the header, then a line for each row. Every number reads back as itself.</summary>
  /// <remarks>
  /// Cells of different width and height take <c>dx</c> and <c>dy</c> in place of <c>cellsize</c>, as GDAL
  /// writes them. Readers tell fractions from whole numbers by their decimal point, so a grid of fractions
  /// that happen to be whole gets one in its first number.
  /// </remarks>
  public static byte[] ToBytes(ArcInfoAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var values = file.Values;
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != values.Length)
      throw new ArgumentException($"The grid holds {values.Length} values for {file.Width}x{file.Height} cells.", nameof(file));
    if (!(file.CellWidth > 0 && file.CellHeight > 0 && double.IsFinite(file.CellWidth) && double.IsFinite(file.CellHeight)))
      throw new ArgumentException("The cell size has to be positive.", nameof(file));
    if (file.LowerLeftX is { } x && !double.IsFinite(x) || file.LowerLeftY is { } y && !double.IsFinite(y))
      throw new ArgumentException("The position of the lower left cell has to be finite.", nameof(file));

    // Whole-number grids have no word for a cell without data, only the marker.
    var marker = file.NoData;
    if (!file.IsFloatingPoint && marker == null && values.Any(double.IsNaN))
      marker = ArcInfoAsciiGridFile.DefaultNoData;

    var gap = !file.IsFloatingPoint && marker is { } known ? known : double.NaN;
    var needsPoint = file.IsFloatingPoint;
    var text = new StringBuilder(values.Length * 4 + 256);
    foreach (var (keyword, value) in ArcInfoAsciiGridHeader.Describe(file))
      if (keyword != "NODATA_value")
        text.Append(keyword.PadRight(13)).Append(value).Append('\n');

    if (marker is { } noData)
      text.Append("NODATA_value ").Append(ArcInfoAsciiGridHeader.Text(noData)).Append('\n');

    for (var i = 0; i < values.Length; ++i) {
      var number = ArcInfoAsciiGridHeader.Text(double.IsNaN(values[i]) ? gap : values[i]);
      text.Append(number);
      if (needsPoint && double.IsFinite(values[i])) {
        if (number.AsSpan().IndexOfAny('.', 'E') < 0)
          text.Append(".0");

        needsPoint = false;
      }

      text.Append((i + 1) % file.Width == 0 ? '\n' : ' ');
    }

    return Encoding.ASCII.GetBytes(text.ToString());
  }

  /// <summary>Writes the coordinate system beside the grid, in a <c>.prj</c> file of the same name.</summary>
  public static void WriteCompanions(ArcInfoAsciiGridFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.Projection != null)
      File.WriteAllText(Path.ChangeExtension(target.FullName, ".prj"), file.Projection, new UTF8Encoding(false));
  }
}
