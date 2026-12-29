using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FileFormat.Nitf;

/// <summary>Where an image lies on Earth.</summary>
/// <param name="Corners">Longitude or easting and latitude or northing of the upper left, upper right, lower right and lower left corner.</param>
/// <param name="CoordinateSystem">The system these are in.</param>
/// <param name="GeoTransform">The six terms that lead from pixels to coordinates, as GDAL orders them.</param>
/// <remarks>
/// Converted from GDAL's <c>nitfimage.c</c> and <c>nitfdataset.cpp</c> (MIT). The subheader gives the centres of the
/// four corner pixels, to a second of arc, a thousandth of a degree or a metre. The extensions <c>BLOCKA</c> and
/// <c>GEOLOB</c> and the tables of CADRG images are more exact.
/// </remarks>
internal sealed record NitfPlace((double X, double Y)[] Corners, string? CoordinateSystem, double[]? GeoTransform) {

  private const string _WGS84 = "EPSG:4326";

  /// <summary>The radius of the sphere that the polar zones of CADRG are drawn on.</summary>
  private const double _ARC_RADIUS = 6378137;

  public static NitfPlace? Of(NitfImage image) {
    var (corners, system) = _FromText(image.CornerSystem, image.CornerText);
    var isCenter = true;
    if (_FromBlocka(image) is { } exact)
      (corners, system) = (exact, _WGS84);

    if (_FromGeolob(image) is { } grid)
      (corners, system, isCenter) = (grid, _WGS84, false);

    if (NitfMapFrame.CornersOf(image) is [var y1, var x1, var y2, var x2, var y3, var x3, var y4, var x4]) {
      (double X, double Y)[] map = [(x1, y1), (x3, y3), (x4, y4), (x2, y2)];
      if (!NitfMapFrame.IsMisplaced(image) || corners != null && Enumerable.Range(0, map.Length).All(i => Math.Abs(map[i].X - corners[i].X) < 0.1 && Math.Abs(map[i].Y - corners[i].Y) < 0.1))
        (corners, isCenter) = (map, false);
    }

    if (corners == null)
      return null;

    // A map that crosses the 180th meridian has its right edge west of the left one.
    var isMap = image.Id == "CADRG" && image.CornerSystem is 'G' or 'D';
    if (isMap && corners[0].X > corners[1].X && corners[3].X > corners[2].X && corners[0].Y > corners[3].Y && corners[1].Y > corners[2].Y) {
      corners[1].X += 360;
      corners[2].X += 360;
    }

    var terms = _Transform(corners, image.Width, image.Height, isCenter);
    return terms == null && isMap && image.Title is { Length: >= 12 } and [.., '9' or 'J'] && _Polar(corners, image) is { } polar ? polar : new(corners, system, terms);
  }

  /// <summary>Places a map around a pole, which is a rectangle once its angles are drawn on a sphere by their distance from there.</summary>
  private static NitfPlace? _Polar((double X, double Y)[] corners, NitfImage image) {
    var isNorth = corners[0].Y > 0;
    var points = Array.ConvertAll(corners, corner => {
      var distance = _ARC_RADIUS * (90 - Math.Abs(corner.Y)) * Math.PI / 180;
      var (sine, cosine) = Math.SinCos(corner.X * Math.PI / 180);
      return (X: distance * sine, Y: distance * (isNorth ? -cosine : cosine));
    });

    static bool IsSame(double first, double second) => Math.Abs(first - second) < 1e-6 * Math.Abs(second);
    var (a, b, c, d) = (points[0], points[1], points[2], points[3]);
    if (!IsSame(a.X, d.X) || !IsSame(b.X, c.X) || !IsSame(a.Y, b.Y) || !IsSame(d.Y, c.Y))
      return null;

    var system = $"PROJCS[\"ARC_System_Zone_{(isNorth ? "09" : "18")}\",GEOGCS[\"GCS_Sphere\",DATUM[\"D_Sphere\",SPHEROID[\"Sphere\",6378137.0,0.0]],"
      + "PRIMEM[\"Greenwich\",0],UNIT[\"degree\",0.0174532925199433]],PROJECTION[\"Azimuthal_Equidistant\"],"
      + $"PARAMETER[\"latitude_of_center\",{(isNorth ? "90" : "-90")}],PARAMETER[\"longitude_of_center\",0],"
      + "PARAMETER[\"false_easting\",0],PARAMETER[\"false_northing\",0],UNIT[\"metre\",1]]";
    return new(points, system, [a.X, (b.X - a.X) / image.Width, 0, a.Y, 0, (d.Y - a.Y) / image.Height]);
  }

  private static double? _Number(ReadOnlySpan<char> text)
    => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? result : null;

  /// <summary>Degrees, minutes and seconds, of which all but the degrees may be blank.</summary>
  private static double? _Angle(ReadOnlySpan<char> text, int degrees, char half) {
    if (_Number(text[..degrees]) is not { } whole)
      return null;

    var result = whole + (_Number(text.Slice(degrees, 2)) ?? 0) / 60 + (_Number(text[(degrees + 2)..]) ?? 0) / 3600;
    return char.ToUpperInvariant(half) is 'S' or 'W' ? -result : result;
  }

  private static ((double X, double Y)[]?, string?) _FromText(char system, string text) {
    if (text.Length != 60)
      return default;

    var corners = new (double X, double Y)[4];
    string? name = system is 'G' or 'D' or 'C' ? _WGS84 : null;
    for (var i = 0; i < corners.Length; ++i) {
      var part = text.AsSpan(i * 15, 15);
      double? x = null, y = null;
      switch (system) {
        case 'G' or 'C':
          (y, x) = (_Angle(part[..6], 2, part[6]), _Angle(part[7..14], 3, part[14]));

          // Up to NITF 2.0, latitudes can be the angle at the centre of the Earth.
          if (system == 'C' && y is { } center)
            y = Math.Atan(Math.Tan(center * Math.PI / 180) / (1 - 0.00669437999014)) * 180 / Math.PI;
          break;
        case 'D':
          (y, x) = (_Number(part[..7]), _Number(part[7..]));
          break;
        case 'N' or 'S':
          (x, y) = (_Number(part[2..8]), _Number(part[8..]));
          if (int.TryParse(part[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var zone) && zone is >= 1 and <= 60)
            name = _Utm(zone, system == 'N');
          break;
        case 'U':
          if (_FromGrid(part) is not { } point || name != null && name != point.System)
            return default;

          (x, y, name) = (point.X, point.Y, point.System);
          break;
      }

      if (x is not { } easting || y is not { } northing)
        return default;

      corners[i] = (easting, northing);
    }

    return (corners, name);
  }

  private static string _Utm(int zone, bool isNorth) => string.Create(CultureInfo.InvariantCulture, $"EPSG:{(isNorth ? 32600 : 32700) + zone}");

  /// <summary>A place in the military grid (MGRS) as an easting and a northing: zone, band, two letters for a square of 100 km, and metres in it.</summary>
  private static (double X, double Y, string System)? _FromGrid(ReadOnlySpan<char> text) {
    const string bands = "CDEFGHJKLMNPQRSTUVWX", rows = "ABCDEFGHJKLMNPQRSTUV";
    var band = bands.IndexOf(char.ToUpperInvariant(text[2]));
    if (!int.TryParse(text[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var zone) || zone is < 1 or > 60 || band < 0
        || _Number(text[5..10]) is not { } east || _Number(text[10..]) is not { } north)
      return null;

    var letters = ((zone - 1) % 3) switch { 0 => "ABCDEFGH", 1 => "JKLMNPQR", _ => "STUVWXYZ" };
    var (column, row) = (letters.IndexOf(char.ToUpperInvariant(text[3])), rows.IndexOf(char.ToUpperInvariant(text[4])));
    if (column < 0 || row < 0)
      return null;

    // The letters of the rows repeat every 2000 km, and those of even zones start with an F.
    if (zone % 2 == 0)
      row = (row + 15) % 20;

    var northing = row * 100000 + north;
    while (northing < _lowestNorthing[band])
      northing += 2000000;

    return ((column + 1) * 100000 + east, northing, _Utm(zone, band >= 10));
  }

  /// <summary>A northing below every point of each band of latitudes.</summary>
  private static readonly int[] _lowestNorthing = [
    1100000, 2000000, 2800000, 3700000, 4600000, 5500000, 6400000, 7300000, 8200000, 9100000,
    0, 800000, 1700000, 2600000, 3500000, 4400000, 5300000, 6200000, 7000000, 7900000,
  ];

  private static string? _Extension(NitfImage image, string name, int length)
    => image.Extensions.FirstOrDefault(e => e.Name == name) is { } found && found.Data.Length == length ? Encoding.Latin1.GetString(found.Data.Span) : null;

  /// <summary>The corners in <c>BLOCKA</c>, if it is about the whole image.</summary>
  private static (double X, double Y)[]? _FromBlocka(NitfImage image) {
    if (_Extension(image, "BLOCKA", 123) is not { } text || _Number(text.AsSpan(7, 5)) != image.Height)
      return null;

    var result = new (double X, double Y)[4];

    // It starts in the upper right.
    for (var i = 0; i < result.Length; ++i) {
      var part = text.AsSpan(34 + i * 21, 21);
      var (y, x) = char.ToUpperInvariant(part[0]) is 'N' or 'S'
        ? (_Angle(part[1..10], 2, part[0]), _Angle(part[11..], 3, part[10]))
        : (_Number(part[..10]), _Number(part[10..]));
      if (x is not { } longitude || y is not { } latitude)
        return null;

      result[(i + 1) % 4] = (longitude, latitude);
    }

    return result;
  }

  /// <summary>The corners that follow from <c>GEOLOB</c>: how many pixels go around the Earth, and where the first one is.</summary>
  private static (double X, double Y)[]? _FromGeolob(NitfImage image) {
    if (_Extension(image, "GEOLOB", 48) is not { } text
        || _Number(text.AsSpan(0, 9)) is not { } across || _Number(text.AsSpan(9, 9)) is not { } down || across <= 0 || down <= 0
        || _Number(text.AsSpan(18, 15)) is not { } left || _Number(text.AsSpan(33, 15)) is not { } top)
      return null;

    var (right, bottom) = (left + image.Width * 360 / across, top - image.Height * 360 / down);
    return [(left, top), (right, top), (right, bottom), (left, bottom)];
  }

  /// <summary>Lays a parallelogram through the corners, unless they are off by more than a quarter of a pixel.</summary>
  private static double[]? _Transform((double X, double Y)[] corners, int width, int height, bool isCenter) {
    var inset = isCenter ? 0.5 : 0;
    var (across, down) = (width - 2 * inset, height - 2 * inset);
    if (across <= 0 || down <= 0)
      return null;

    var (a, b, c, d) = (corners[0], corners[1], corners[2], corners[3]);
    double Across(double first, double second, double third, double fourth) => (second - first + (third - fourth)) / 2 / across;
    double Down(double first, double second, double third, double fourth) => (fourth - first + (third - second)) / 2 / down;
    var (columnX, columnY) = (Across(a.X, b.X, c.X, d.X), Across(a.Y, b.Y, c.Y, d.Y));
    var (rowX, rowY) = (Down(a.X, b.X, c.X, d.X), Down(a.Y, b.Y, c.Y, d.Y));
    if (columnX * rowY - columnY * rowX == 0)
      return null;

    var startX = (a.X + b.X + c.X + d.X) / 4 - columnX * width / 2 - rowX * height / 2;
    var startY = (a.Y + b.Y + c.Y + d.Y) / 4 - columnY * width / 2 - rowY * height / 2;
    var tolerance = 0.25 * 0.5 * (Math.Abs(columnX) + Math.Abs(columnY) + Math.Abs(rowX) + Math.Abs(rowY));
    (double X, double Y)[] pixels = [(inset, inset), (width - inset, inset), (width - inset, height - inset), (inset, height - inset)];
    for (var i = 0; i < pixels.Length; ++i)
      if (Math.Abs(startX + pixels[i].X * columnX + pixels[i].Y * rowX - corners[i].X) > tolerance
          || Math.Abs(startY + pixels[i].X * columnY + pixels[i].Y * rowY - corners[i].Y) > tolerance)
        return null;

    return [startX, columnX, rowX, startY, columnY, rowY];
  }
}
