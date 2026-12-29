using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Grib;

/// <summary>The grid of a field: its columns and rows, the order in which its points are stored, and where it lies.</summary>
/// <remarks>
/// The offsets are those of WMO's <em>Manual on Codes</em>, FM 92 GRIB, as ecCodes' definitions have them. The places
/// follow GDAL's <c>gribdataset.cpp</c> (MIT), so that both state the same.
/// </remarks>
public sealed class GribGrid {

  private const int _RUNS_WEST = 0x80;
  private const int _RUNS_NORTH = 0x40;
  private const int _COLUMN_BY_COLUMN = 0x20;
  private const int _TURNS = 0x10;

  /// <summary>Which grids of GRIB 1 are laid out like which of GRIB 2.</summary>
  private static readonly Dictionary<int, int> _templates = new() {
    [0] = 0, [1] = 10, [3] = 30, [4] = 40, [5] = 20, [8] = 31, [10] = 1, [13] = 30, [14] = 41, [20] = 2, [24] = 42, [30] = 3, [34] = 43, [90] = 90,
  };

  /// <summary>Where the byte with the scanning mode lies in the templates of GRIB 2 that have rows and columns.</summary>
  private static readonly Dictionary<int, int> _scanOffsets = new() {
    [0] = 71, [1] = 71, [2] = 71, [3] = 71, [4] = 47, [5] = 47, [10] = 59, [12] = 59, [13] = 59, [20] = 64, [23] = 64, [30] = 64, [31] = 64, [33] = 64,
    [40] = 71, [41] = 71, [42] = 71, [43] = 71, [90] = 63, [110] = 56, [140] = 63,
  };

  private readonly byte[] _section;
  private readonly int _scan;
  private readonly GribPlace? _place;

  /// <param name="edition">1 or 2.</param>
  /// <param name="section">Section 2 of GRIB 1 or section 3 of GRIB 2.</param>
  /// <param name="stated">How many points the data have, where only they say so, and otherwise -1.</param>
  /// <param name="center">The centre the message is from, where that is known.</param>
  internal GribGrid(int edition, ReadOnlySpan<byte> section, long stated = -1, int center = 255) {
    this.Edition = edition;
    this._section = section.ToArray();
    var isFirst = edition == 1;
    if (isFirst) {
      this.Number = (int)GribNumbers.Unsigned(section, 5, 1);
      this.Template = _templates.GetValueOrDefault(this.Number, -1);
    } else {
      this.Number = this.Template = (int)GribNumbers.Unsigned(section, 12, 2);
      stated = GribNumbers.Unsigned(section, 6, 4);
      if (GribNumbers.Unsigned(section, 5, 1) != 0)
        this.Template = -1;
    }

    if (!_scanOffsets.TryGetValue(this.Template, out var scanOffset)) {
      this.PointCount = Math.Max(0, stated);
      this.Refusal = $"A GRIB {edition} grid of type {this.Number} has no rows and columns.";
      return;
    }

    var (columns, rows) = isFirst ? (GribNumbers.Unsigned(section, 6, 2), GribNumbers.Unsigned(section, 8, 2)) : (GribNumbers.Unsigned(section, 30, 4), GribNumbers.Unsigned(section, 34, 4));
    this._scan = (int)GribNumbers.Unsigned(section, isFirst ? 27 : scanOffset, 1);
    if (rows is 0 or > int.MaxValue)
      throw new InvalidDataException($"A GRIB grid has {rows} rows.");

    this.Height = (int)rows;
    this._place = GribPlace.Read(edition, this.Template, section, center);
    if (columns == (isFirst ? ushort.MaxValue : uint.MaxValue) || !isFirst && GribNumbers.Unsigned(section, 10, 1) != 0 && GribNumbers.Unsigned(section, 11, 1) != 0) {
      this.RowLengths = this._ReadRowLengths(scanOffset, ref stated);
      columns = (uint)this.RowLengths.Max();
      this.PointCount = this.RowLengths.Sum(static l => (long)l);
    } else
      this.PointCount = (long)columns * rows;

    if (columns is 0 or > int.MaxValue)
      throw new InvalidDataException($"A GRIB grid has {columns} columns.");

    this.Width = (int)columns;
    if (stated >= 0 && stated != this.PointCount && (!isFirst || this.RowLengths != null))
      throw new InvalidDataException($"A GRIB grid of {this.Width}x{this.Height} has {stated} points instead of {this.PointCount}.");
    if (this.RowLengths != null && (this._scan & _COLUMN_BY_COLUMN) != 0)
      this.Refusal = "A GRIB grid whose rows differ in length is stored column by column.";
  }

  /// <summary>The edition of GRIB, 1 or 2.</summary>
  public int Edition { get; }

  /// <summary>What the edition calls the kind of grid: a data representation type of GRIB 1 or a template of GRIB 2.</summary>
  public int Number { get; }

  /// <summary>The template of GRIB 2 that has the same fields, or -1.</summary>
  internal int Template { get; }

  /// <summary>How many columns there are; where the rows differ in length, how many the longest has.</summary>
  public int Width { get; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; }

  /// <summary>How many points there are.</summary>
  public long PointCount { get; }

  /// <summary>The order of the points, by code table 3.4 or by code table 8 of GRIB 1.</summary>
  internal int ScanningMode => this._scan;

  /// <summary>How many points each stored row has where they differ, as on reduced grids, or <c>null</c>.</summary>
  public IReadOnlyList<int>? RowLengths { get; }

  /// <summary>Why the grid cannot be shown, or <c>null</c>.</summary>
  public string? Refusal { get; }

  /// <summary>The section as it is stored.</summary>
  public ReadOnlySpan<byte> Section => this._section;

  /// <summary>
  /// Where the picture lies, as the six terms GDAL uses: the left edge, the width of a pixel, a turn, the upper edge,
  /// a turn, and the height of a pixel, which is negative. <c>null</c> where that is not known.
  /// </summary>
  public IReadOnlyList<double>? GeoTransform => field ??= this.Refusal == null ? this._place?.GeoTransform(this.Width, this.Height, this.RowLengths != null, (this._scan & _RUNS_WEST) != 0, (this._scan & _RUNS_NORTH) != 0) : null;

  /// <summary>What the terms refer to, as well-known text.</summary>
  public string? CoordinateSystem => this._place?.CoordinateSystem;

  /// <summary>How many points one run through the data has, row by row or column by column.</summary>
  internal int[] LengthsOfRuns()
    => this.RowLengths is { } lengths ? [.. lengths]
      : (this._scan & _COLUMN_BY_COLUMN) != 0 ? [.. Enumerable.Repeat(this.Height, this.Width)]
      : [.. Enumerable.Repeat(this.Width, this.Height)];

  private int[] _ReadRowLengths(int scanOffset, ref long stated) {
    var isFirst = this.Edition == 1;
    int start, size;
    var isCircle = isFirst;
    if (isFirst) {
      var vertical = this._section[3];
      start = this._section[4] is 0 or 255 ? 32 : this._section[4] - 1 + vertical * 4;
      size = 2;
    } else {
      size = this._section[10];
      isCircle = this._section[11] == 1;
      start = this._section.Length - size * this.Height;
      if (size is 0 or > 4 || start <= scanOffset)
        throw new InvalidDataException("A GRIB grid does not say how many points its rows have.");
    }

    if ((long)start + (long)size * this.Height > this._section.Length)
      throw new InvalidDataException("A GRIB grid does not say how many points its rows have.");

    var result = new int[this.Height];
    for (var i = 0; i < result.Length; ++i) {
      var length = GribNumbers.Unsigned(this._section, start + i * size, size);
      result[i] = length <= int.MaxValue ? (int)length : throw new InvalidDataException($"A GRIB grid has a row of {length} points.");
    }

    // On part of the globe the numbers may be those of whole circles.
    var sum = result.Sum(static l => (long)l);
    if (isCircle && this._place is { } place && (stated >= 0 ? sum > stated : !place.IsRound(result.Max()) && place.IsGaussian)) {
      var legacy = Array.ConvertAll(result, place.PointsOfLegacy);
      result = legacy.Sum(static l => (long)l) == stated ? legacy : Array.ConvertAll(result, place.PointsOf);

      // The number of points in GRIB 1 is only known up to the bits left over.
      if (isFirst && result.Sum(static l => (long)l) < stated)
        stated = -1;
    } else if (isFirst && stated >= sum)
      stated = -1;

    return result;
  }

  /// <summary>Says for each pixel, from the upper left, which stored point it shows.</summary>
  internal int[] PointsOfPixels() {
    if (this.Refusal != null)
      throw new NotSupportedException(this.Refusal);

    var result = new int[checked(this.Width * this.Height)];
    var (runsWest, runsNorth, turns) = ((this._scan & _RUNS_WEST) != 0, (this._scan & _RUNS_NORTH) != 0, (this._scan & _TURNS) != 0);
    if (this.RowLengths is { } lengths) {
      var start = 0;
      for (var row = 0; row < this.Height; start += lengths[row++]) {
        var at = (runsNorth ? this.Height - 1 - row : row) * this.Width;
        for (var x = 0; x < this.Width; ++x) {
          var point = this._place?.IsRound(this.Width) == true ? (int)Math.Round((double)x * lengths[row] / this.Width) % Math.Max(1, lengths[row])
            : this.Width == 1 ? 0 : (int)Math.Round((double)x * (lengths[row] - 1) / (this.Width - 1));
          if (runsWest != (turns && (row & 1) != 0))
            point = lengths[row] - 1 - point;

          result[at + x] = lengths[row] == 0 ? -1 : start + point;
        }
      }

      return result;
    }

    var isByColumn = (this._scan & _COLUMN_BY_COLUMN) != 0;
    for (int y = 0, at = 0; y < this.Height; ++y)
      for (var x = 0; x < this.Width; ++x, ++at) {
        var column = runsWest ? this.Width - 1 - x : x;
        var row = runsNorth ? this.Height - 1 - y : y;
        result[at] = isByColumn
          ? column * this.Height + (turns && (column & 1) != 0 ? this.Height - 1 - row : row)
          : row * this.Width + (turns && (row & 1) != 0 ? this.Width - 1 - column : column);
      }

    return result;
  }

  /// <summary>Makes a grid of longitudes and latitudes for GRIB 2.</summary>
  /// <param name="width">How many columns there are.</param>
  /// <param name="height">How many rows there are.</param>
  /// <param name="west">Longitude of the first column in degrees.</param>
  /// <param name="north">Latitude of the first row in degrees.</param>
  /// <param name="stepX">Degrees from one column to the next.</param>
  /// <param name="stepY">Degrees from one row down to the next.</param>
  /// <remarks>Everything is kept to a millionth of a degree. The earth is the ellipsoid of WGS 84.</remarks>
  public static GribGrid LatitudeLongitude(int width, int height, double west, double north, double stepX, double stepY) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
    static int Micro(double degrees) => checked((int)Math.Round(degrees * 1000000));

    var east = west + (width - 1) * stepX;
    var south = north - (height - 1) * stepY;
    if (!(stepX > 0) || !(stepY > 0) || !(Math.Abs(north) <= 90) || !(south >= -90 - 1e-6) || !(Math.Abs(west) <= 360) || !(east - west <= 360))
      throw new ArgumentOutOfRangeException(nameof(stepX), $"A grid from {north} N {west} E to {south} N {east} E does not fit the globe.");

    static double Turn(double longitude) => longitude < 0 ? longitude + 360 : longitude >= 360 ? longitude - 360 : longitude;
    var section = new byte[72];
    GribNumbers.PutUnsigned(section, 0, 4, 72);
    section[4] = 3;
    GribNumbers.PutUnsigned(section, 6, 4, checked((uint)(width * height)));
    section[14] = 5;
    section.AsSpan(15, 15).Fill(255);
    GribNumbers.PutUnsigned(section, 30, 4, (uint)width);
    GribNumbers.PutUnsigned(section, 34, 4, (uint)height);
    section.AsSpan(42, 4).Fill(255);
    GribNumbers.PutSigned(section, 46, 4, Micro(north));
    GribNumbers.PutSigned(section, 50, 4, Micro(Turn(west)));
    section[54] = 0x30;
    GribNumbers.PutSigned(section, 55, 4, Micro(Math.Max(south, -90)));
    GribNumbers.PutSigned(section, 59, 4, Micro(Turn(east)));
    GribNumbers.PutUnsigned(section, 63, 4, (uint)Micro(stepX));
    GribNumbers.PutUnsigned(section, 67, 4, (uint)Micro(stepY));
    return new(2, section);
  }
}
