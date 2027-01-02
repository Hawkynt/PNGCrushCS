using System;
using System.IO;
using System.Text;

namespace FileFormat.ArcInfoAsciiGrid;

/// <summary>Reads Arc/Info ASCII grids.</summary>
public static class ArcInfoAsciiGridReader {

  /// <summary>The largest <c>.prj</c> file read; a coordinate system takes a few hundred bytes.</summary>
  private const int _LARGEST_PROJECTION = 1 << 20;

  /// <summary>Reads a grid and, where there is one, the <c>.prj</c> file beside it.</summary>
  public static ArcInfoAsciiGridFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Arc/Info ASCII grid not found.", file.FullName);

    var grid = FromSpan(File.ReadAllBytes(file.FullName));
    return ReadProjection(file) is { } projection ? _WithCells(grid, grid.Values, grid.IsFloatingPoint, projection) : grid;
  }

  /// <summary>The text of the <c>.prj</c> file beside a grid, or <c>null</c>.</summary>
  internal static string? ReadProjection(FileInfo file) {
    foreach (var extension in new[] { ".prj", ".PRJ" }) {
      var companion = new FileInfo(Path.ChangeExtension(file.FullName, extension));
      if (companion.Exists && companion.Length <= _LARGEST_PROJECTION)
        return File.ReadAllText(companion.FullName, Encoding.UTF8);
    }

    return null;
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static ArcInfoAsciiGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static ArcInfoAsciiGridFile FromSpan(ReadOnlySpan<byte> data) => Read(data, allowPartial: false);

  /// <summary>Reads a grid, or as much of one as there is.</summary>
  /// <param name="data">The file or its start.</param>
  /// <param name="allowPartial">Whether to return the cells found when there are fewer than the header states.</param>
  internal static ArcInfoAsciiGridFile Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (!ArcInfoAsciiGridHeader.IsStart(data))
      throw new InvalidDataException("Not an Arc/Info ASCII grid: it does not open with a header keyword and a number.");

    var header = ArcInfoAsciiGridHeader.Parse(data, out var position);

    // Every cell but the last takes a character and a separator, which bounds what the header can claim.
    var count = (long)header.Width * header.Height;
    var possible = (data.Length - position + 1L) / 2;
    if (count > possible && !allowPartial)
      throw new InvalidDataException($"The header states {header.Width}x{header.Height} cells, more than the {data.Length - position} bytes after it can hold.");

    var values = new double[(int)Math.Min(count, possible)];
    var isFloatingPoint = header.IsFloatingPoint;
    for (var i = 0; i < values.Length; ++i) {
      var token = ArcInfoAsciiGridHeader.NextToken(data, ref position);
      if (token.Length == 0 || allowPartial && position == data.Length && count > i + 1) {
        if (allowPartial)
          return _WithCells(header, values[..i], isFloatingPoint, null);

        throw new InvalidDataException($"The grid ends after {i} of {count} cells.");
      }

      if (!ArcInfoAsciiGridHeader.TryNumber(token, out values[i], out var isFraction))
        throw new InvalidDataException($"Cell {i % header.Width} of row {i / header.Width} is not a number.");

      isFloatingPoint |= isFraction;
    }

    if (ArcInfoAsciiGridHeader.NextToken(data, ref position).Length != 0 && !allowPartial)
      throw new InvalidDataException($"More values follow the {header.Width}x{header.Height} cells the header states.");

    return _WithCells(header, values, isFloatingPoint, null);
  }

  private static ArcInfoAsciiGridFile _WithCells(ArcInfoAsciiGridFile header, double[] values, bool isFloatingPoint, string? projection) => new() {
    Width = header.Width,
    Height = header.Height,
    LowerLeftX = header.LowerLeftX,
    LowerLeftY = header.LowerLeftY,
    IsXCenter = header.IsXCenter,
    IsYCenter = header.IsYCenter,
    CellWidth = header.CellWidth,
    CellHeight = header.CellHeight,
    NoData = header.NoData,
    IsFloatingPoint = isFloatingPoint,
    Values = values,
    Projection = projection,
  };
}
