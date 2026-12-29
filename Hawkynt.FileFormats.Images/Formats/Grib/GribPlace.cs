using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FileFormat.Grib;

/// <summary>Where a grid lies: the shape of the earth, the projection and the first point.</summary>
/// <remarks>
/// Projections are computed by the formulas of John P. Snyder, <em>Map Projections: A Working Manual</em> (USGS
/// Professional Paper 1395, 1987), whose numbers stand beside them.
/// </remarks>
internal sealed class GribPlace {

  /// <summary>The number of the National Centers for Environmental Prediction of the USA.</summary>
  private const int _NCEP = 7;

  private readonly int _template;
  private double _major;
  private double _minor;
  private double _lat1, _lon1, _lat2, _lon2, _stepX, _stepY;

  /// <summary>Latitude at which the grid lengths hold, longitude of the upright meridian, and the parallels that are cut.</summary>
  private double _trueLatitude, _meridian, _parallel1, _parallel2;

  private double _left, _top, _scale, _falseEasting, _falseNorthing;
  private double _poleLatitude, _poleLongitude, _angle;

  private GribPlace(int template) => this._template = template;

  /// <summary>Whether the rows are the latitudes of a Gaussian quadrature.</summary>
  public bool IsGaussian => this._template is >= 40 and <= 43;

  private bool _IsAngular => this._template is <= 3 or >= 40 and <= 43;

  private bool _IsRotated => this._template is 1 or 3 or 41 or 43;

  private bool _IsStretched => this._template is 2 or 3 or 42 or 43;

  /// <summary>Reads what a grid says about its place.</summary>
  /// <returns><c>null</c> where the template says too little or something not known here.</returns>
  public static GribPlace? Read(int edition, int template, ReadOnlySpan<byte> section, int center) {
    var result = new GribPlace(template);
    return edition == 1 ? result._ReadFirst(section, center) ? result : null : result._ReadSecond(section) ? result : null;
  }

  private bool _ReadFirst(ReadOnlySpan<byte> s, int center) {
    const double milli = 1e-3;
    double Degrees(ReadOnlySpan<byte> section, int offset) => GribNumbers.Signed(section, offset, 3) * milli;

    if (s.Length < 28)
      return false;

    // The second bit of the flags: a sphere, or the ellipsoid of the International Astronomical Union of 1965. The
    // models of NCEP use a larger sphere than the one WMO states, which GDAL takes for all of its files as well.
    var radius = center == _NCEP ? 6371200 : 6367470;
    (this._major, this._minor) = (s[16] & 0x40) != 0 ? (6378160, 6356775) : (radius, radius);
    (this._lat1, this._lon1) = (Degrees(s, 10), Degrees(s, 13));
    if (this._IsAngular) {
      (this._lat2, this._lon2) = (Degrees(s, 17), Degrees(s, 20));
      this._stepX = GribNumbers.Unsigned(s, 23, 2) is < ushort.MaxValue and var x && (s[16] & 0x80) != 0 ? x * milli : double.NaN;
      this._stepY = !this.IsGaussian && GribNumbers.Unsigned(s, 25, 2) is < ushort.MaxValue and var y && (s[16] & 0x80) != 0 ? y * milli : double.NaN;
      if (this._IsRotated && s.Length >= 42)
        (this._poleLatitude, this._poleLongitude, this._angle) = (Degrees(s, 32), Degrees(s, 35), GribNumbers.IbmFloat(s, 38));

      return true;
    }

    switch (this._template) {
      case 10:
        (this._trueLatitude, this._stepX, this._stepY) = (Degrees(s, 23), GribNumbers.Signed(s, 28, 3), GribNumbers.Signed(s, 31, 3));
        return true;
      case 20:
        (this._meridian, this._stepX, this._stepY) = (Degrees(s, 17), GribNumbers.Unsigned(s, 20, 3), GribNumbers.Unsigned(s, 23, 3));
        this._trueLatitude = (s[26] & 0x80) != 0 ? -60 : 60;
        return true;
      case 30 or 31 when s.Length >= 34:
        (this._meridian, this._stepX, this._stepY) = (Degrees(s, 17), GribNumbers.Unsigned(s, 20, 3), GribNumbers.Unsigned(s, 23, 3));
        (this._parallel1, this._parallel2) = (Degrees(s, 28), Degrees(s, 31));
        this._trueLatitude = this._parallel1;
        return true;
      default:
        return false;
    }
  }

  private bool _ReadSecond(ReadOnlySpan<byte> s) {
    const double micro = 1e-6;
    static double Milli(ReadOnlySpan<byte> section, int offset) => GribNumbers.Unsigned(section, offset, 4) * 1e-3;
    // Some producers write negative angles as two's complements, which as sign and magnitude are more than a circle.
    static double Degrees(ReadOnlySpan<byte> section, int offset)
      => (GribNumbers.Int(section, offset) is var angle && angle < -360000000 ? (int)GribNumbers.Unsigned(section, offset, 4) : angle) * micro;

    if (!this._ReadEarth(s))
      return false;

    if (this._template is <= 3 or >= 40 and <= 43) {
      var (basic, parts) = (GribNumbers.Unsigned(s, 38, 4), GribNumbers.Unsigned(s, 42, 4));
      var unit = basic is 0 or uint.MaxValue || parts is 0 or uint.MaxValue ? micro : (double)basic / parts;
      (this._lat1, this._lon1) = (GribNumbers.Int(s, 46) * unit, GribNumbers.Int(s, 50) * unit);
      (this._lat2, this._lon2) = (GribNumbers.Int(s, 55) * unit, GribNumbers.Int(s, 59) * unit);
      this._stepX = GribNumbers.Unsigned(s, 63, 4) is < uint.MaxValue and var x ? x * unit : double.NaN;
      this._stepY = !this.IsGaussian && GribNumbers.Unsigned(s, 67, 4) is < uint.MaxValue and var y ? y * unit : double.NaN;
      if (this._IsRotated)
        (this._poleLatitude, this._poleLongitude, this._angle) = (Degrees(s, 72), Degrees(s, 76), GribNumbers.Float(s, 80));

      return true;
    }

    if (this._template is 4 or 5 or 90 or 110)
      return false;

    (this._lat1, this._lon1) = (Degrees(s, 38), Degrees(s, 42));
    switch (this._template) {
      case 10 or 13:
        this._trueLatitude = Degrees(s, 47);
        (this._stepX, this._stepY) = (Milli(s, 64), Milli(s, 68));
        return GribNumbers.Unsigned(s, 60, 4) == 0;
      case 12:
        // The first point is stated in the projection itself, all lengths in centimetres.
        (this._trueLatitude, this._meridian, this._scale) = (this._lat1, this._lon1, _Shortest(GribNumbers.Float(s, 47)));
        (this._falseEasting, this._falseNorthing) = (GribNumbers.Int(s, 51) / 100d, GribNumbers.Int(s, 55) / 100d);
        (this._stepX, this._stepY) = (GribNumbers.Unsigned(s, 60, 4) / 100d, GribNumbers.Unsigned(s, 64, 4) / 100d);
        (this._left, this._top) = (Math.Min(GribNumbers.Int(s, 68), GribNumbers.Int(s, 76)) / 100d, Math.Max(GribNumbers.Int(s, 72), GribNumbers.Int(s, 80)) / 100d);
        return true;
      case 140:
        (this._trueLatitude, this._meridian) = (Degrees(s, 46), Degrees(s, 50));
        (this._stepX, this._stepY) = (Milli(s, 55), Milli(s, 59));
        return true;
      default:
        (this._trueLatitude, this._meridian) = (Degrees(s, 47), Degrees(s, 51));
        (this._stepX, this._stepY) = (Milli(s, 55), Milli(s, 59));
        if (this._template is 30 or 31 or 33)
          (this._parallel1, this._parallel2) = (Degrees(s, 65), Degrees(s, 69));

        return true;
    }
  }

  /// <summary>Takes 0.9996 for what a single stores of it.</summary>
  private static double _Shortest(float value) => double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

  /// <summary>Reads the shape of the earth by code table 3.2.</summary>
  private bool _ReadEarth(ReadOnlySpan<byte> s) {
    static double Scaled(ReadOnlySpan<byte> section, int offset) => GribNumbers.Unsigned(section, offset + 1, 4) / Math.Pow(10, GribNumbers.Signed(section, offset, 1));

    (this._major, this._minor) = GribNumbers.Unsigned(s, 14, 1) switch {
      0 => (6367470, 6367470),
      1 when Scaled(s, 15) is var radius => (radius, radius),
      2 => (6378160, 6356775),
      3 => (Scaled(s, 20) * 1000, Scaled(s, 25) * 1000),
      4 => (6378137, 6378137 * (1 - 1 / 298.257222101)),
      5 => (6378137, 6378137 * (1 - 1 / 298.257223563)),
      6 => (6371229, 6371229),
      7 => (Scaled(s, 20), Scaled(s, 25)),
      8 => (6371200, 6371200),
      9 => (6377563.396, 6356256.909),
      _ => (0, 0),
    };

    // An earth of the size of a moon or of a star is a mistake in the file.
    return this._minor is > 6000000 and < 7000000 && this._major >= this._minor && this._major < 7000000;
  }

  private double _Span => this._lon2 >= this._lon1 ? this._lon2 - this._lon1 : this._lon2 - this._lon1 + 360;

  /// <summary>Whether that many points go all the way around the globe.</summary>
  public bool IsRound(int count) => count > 0 && this._IsAngular && this._Span + 360d / count * 1.1 >= 360;

  /// <summary>Counts the points of a whole circle that lie between the first and the last longitude.</summary>
  public int PointsOf(int circle) {
    if (circle <= 0)
      return 0;

    // Longitudes are rounded in the file, so the ends reach out a little.
    const double tolerance = 1e-3;
    var west = this._lon1 < 0 ? this._lon1 + 360 : this._lon1;
    var first = Math.Ceiling((west - tolerance) * circle / 360);
    var last = Math.Floor((west + this._Span + tolerance) * circle / 360);
    return (int)Math.Clamp(last - first + 1, 0, circle);
  }

  /// <summary>Counts them as ECMWF's older programs did, whose files have a point more in some rows.</summary>
  /// <remarks>Follows <c>grib_get_reduced_row_legacy</c> of ecCodes (Apache-2.0).</remarks>
  public int PointsOfLegacy(int circle) {
    if (circle <= 0)
      return 0;

    var first = this._lon2 < this._lon1 ? this._lon1 - 360 : this._lon1;
    var count = (int)(this._Span * circle / 360) + 1;
    var (from, to) = ((long)(first * circle / 360), (long)(this._lon2 * circle / 360));
    if (to - from + 1 < count && !((from - 1) * 360d / circle > first) && !((to + 1) * 360d / circle < this._lon2))
      --count;

    return Math.Min(count, circle);
  }

  public double[]? GeoTransform(int width, int height, bool isReduced, bool runsWest, bool runsNorth) {
    double left, top;
    var (stepX, stepY) = (this._stepX, this._stepY);
    if (this._IsAngular) {
      if (this._IsStretched)
        return null;

      (left, top) = (runsWest ? this._lon2 : this._lon1, Math.Max(this._lat1, this._lat2));
      var right = runsWest ? this._lon1 : this._lon2;
      if (isReduced)
        stepX = this.IsRound(width) ? 360d / width : double.NaN;

      // The corners are more exact than the steps, unless they contradict each other.
      var (evenX, evenY) = (width == 1 ? stepX : (left > right ? 360 - (left - right) : right - left) / (width - 1), height == 1 ? stepY : Math.Abs(this._lat1 - this._lat2) / (height - 1));
      stepX = evenX < 0 || Math.Abs(evenX - stepX) > 0.002 ? stepX : evenX;
      stepY = evenY < 0 || Math.Abs(evenY - stepY) > 0.002 ? stepY : evenY;

      // Longitudes run from 0 to 360 in GRIB 2 and from -180 to 180 elsewhere.
      if (left >= 180)
        left -= 360;
    } else if (this._template == 12)
      (left, top) = (this._left, this._top);
    else {
      (left, top) = this._Project(this._lat1, this._lon1);
      if (runsWest)
        left -= (width - 1) * stepX;
      if (runsNorth)
        top += (height - 1) * stepY;
    }

    double[] result = [left - stepX / 2, stepX, 0, top + stepY / 2, 0, -stepY];
    return Array.TrueForAll(result, double.IsFinite) && stepX > 0 && stepY > 0 ? result : null;
  }

  private (double X, double Y) _Project(double latitude, double longitude) {
    static double Radians(double degrees) => degrees * Math.PI / 180;

    var a = this._major;
    var e2 = 1 - this._minor / a * (this._minor / a);
    var e = Math.Sqrt(e2);
    var phi = Radians(latitude);
    var lambda = Radians(Math.IEEERemainder(longitude - this._meridian, 360));
    var trueLatitude = Radians(this._trueLatitude);

    // (14-15), (15-9) and (3-12)
    double M(double p) => Math.Cos(p) / Math.Sqrt(1 - e2 * Math.Sin(p) * Math.Sin(p));
    double T(double p) => Math.Tan(Math.PI / 4 - p / 2) / Math.Pow((1 - e * Math.Sin(p)) / (1 + e * Math.Sin(p)), e / 2);
    double Q(double p) => e == 0 ? 2 * Math.Sin(p)
      : (1 - e2) * (Math.Sin(p) / (1 - e2 * Math.Sin(p) * Math.Sin(p)) - Math.Log((1 - e * Math.Sin(p)) / (1 + e * Math.Sin(p))) / (2 * e));

    switch (this._template) {
      case 10 or 13: {
        // (7-6), (7-7), with the scale that makes the stated latitude true.
        var scale = a * M(trueLatitude);
        return (scale * lambda, -scale * Math.Log(T(phi)));
      }
      case 20 or 23: {
        // (21-30) to (21-34)
        var south = trueLatitude < 0 ? -1 : 1;
        var pole = Math.Abs(Math.Abs(trueLatitude) - Math.PI / 2) < 1e-10;
        var rho = pole ? 2 * a * T(south * phi) / Math.Sqrt(Math.Pow(1 + e, 1 + e) * Math.Pow(1 - e, 1 - e)) : a * M(trueLatitude) * T(south * phi) / T(south * trueLatitude);
        return (rho * Math.Sin(lambda), -south * rho * Math.Cos(lambda));
      }
      case 30 or 33: {
        // (15-7) to (15-11)
        var (phi1, phi2) = (Radians(this._parallel1), Radians(this._parallel2));
        var n = Math.Abs(phi1 - phi2) < 1e-10 ? Math.Sin(phi1) : (Math.Log(M(phi1)) - Math.Log(M(phi2))) / (Math.Log(T(phi1)) - Math.Log(T(phi2)));
        var f = M(phi1) / (n * Math.Pow(T(phi1), n));
        double Rho(double p) => a * f * Math.Pow(T(p), n);
        return (Rho(phi) * Math.Sin(n * lambda), Rho(trueLatitude) - Rho(phi) * Math.Cos(n * lambda));
      }
      case 31: {
        // (14-1) to (14-14)
        var (phi1, phi2) = (Radians(this._parallel1), Radians(this._parallel2));
        var n = Math.Abs(phi1 - phi2) < 1e-10 ? Math.Sin(phi1) : (M(phi1) * M(phi1) - M(phi2) * M(phi2)) / (Q(phi2) - Q(phi1));
        var c = M(phi1) * M(phi1) + n * Q(phi1);
        double Rho(double p) => a * Math.Sqrt(c - n * Q(p)) / n;
        return (Rho(phi) * Math.Sin(n * lambda), Rho(trueLatitude) - Rho(phi) * Math.Cos(n * lambda));
      }
      case 140: {
        // (24-17) to (24-26), and at a pole what they become there.
        var full = Q(Math.PI / 2);
        var radius = a * Math.Sqrt(full / 2);
        if (Math.Abs(Math.Abs(trueLatitude) - Math.PI / 2) < 1e-10) {
          var south = Math.Sign(trueLatitude);
          var rho = a * Math.Sqrt(Math.Max(0, full - south * Q(phi)));
          return (rho * Math.Sin(lambda), -south * rho * Math.Cos(lambda));
        }

        var (beta, beta1) = (Math.Asin(Math.Clamp(Q(phi) / full, -1, 1)), Math.Asin(Q(trueLatitude) / full));
        var d = a * M(trueLatitude) / (radius * Math.Cos(beta1));
        var b = radius * Math.Sqrt(2 / (1 + Math.Sin(beta1) * Math.Sin(beta) + Math.Cos(beta1) * Math.Cos(beta) * Math.Cos(lambda)));
        return (b * d * Math.Cos(beta) * Math.Sin(lambda), b / d * (Math.Cos(beta1) * Math.Sin(beta) - Math.Sin(beta1) * Math.Cos(beta) * Math.Cos(lambda)));
      }
      default:
        return (double.NaN, double.NaN);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Well-known text
  // ------------------------------------------------------------------------------------------

  /// <summary>The coordinate system: WKT 1, and for a turned globe, which that cannot say, WKT 2.</summary>
  public string? CoordinateSystem {
    get {
      if (this._IsStretched)
        return null;

      static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
      static double Center(double longitude) => longitude > 180 ? longitude - 360 : longitude;

      var isWgs84 = this._major == 6378137 && Math.Abs(this._InverseFlattening - 298.257223563) < 1e-9;
      var (datum, ellipsoid) = isWgs84 ? ("WGS_1984", "WGS 84") : ("unknown", this._major == this._minor ? "Sphere" : "Spheroid of the GRIB file");
      var shape = $"\"{ellipsoid}\",{Text(this._major)},{Text(this._InverseFlattening)}";
      if (this._IsRotated)
        return $"GEOGCRS[\"Coordinate system of the GRIB file\",BASEGEOGCRS[\"Coordinate system of the GRIB file\",DATUM[\"{datum}\",ELLIPSOID[{shape},LENGTHUNIT[\"metre\",1]]],"
          + "PRIMEM[\"Greenwich\",0,ANGLEUNIT[\"degree\",0.0174532925199433]]],DERIVINGCONVERSION[\"Pole rotation (GRIB convention)\",METHOD[\"Pole rotation (GRIB convention)\"],"
          + string.Join(',', new[] {
            ("Latitude of the southern pole (GRIB convention)", this._poleLatitude), ("Longitude of the southern pole (GRIB convention)", Center(this._poleLongitude)), ("Axis rotation (GRIB convention)", this._angle),
          }.Select(static p => $"PARAMETER[\"{p.Item1}\",{Text(p.Item2)},ANGLEUNIT[\"degree\",0.0174532925199433]]"))
          + "],CS[ellipsoidal,2],AXIS[\"latitude\",north,ORDER[1],ANGLEUNIT[\"degree\",0.0174532925199433]],AXIS[\"longitude\",east,ORDER[2],ANGLEUNIT[\"degree\",0.0174532925199433]]]";

      var geographic = $"GEOGCS[\"{(isWgs84 ? "WGS 84" : "Coordinate system of the GRIB file")}\",DATUM[\"{datum}\",SPHEROID[{shape}]],PRIMEM[\"Greenwich\",0],UNIT[\"degree\",0.0174532925199433]]";
      if (this._IsAngular)
        return geographic;

      const string first = "standard_parallel_1", second = "standard_parallel_2", origin = "latitude_of_origin", center = "central_meridian", scale = "scale_factor";
      (string Name, (string, double)[] Parameters)? projection = this._template switch {
        10 or 13 when this._trueLatitude == 0 => ("Mercator_1SP", [(center, 0), (scale, 1)]),
        10 or 13 => ("Mercator_2SP", [(first, this._trueLatitude), (center, 0)]),
        12 => ("Transverse_Mercator", [(origin, this._trueLatitude), (center, Center(this._meridian)), (scale, this._scale)]),
        20 or 23 => ("Polar_Stereographic", [(origin, this._trueLatitude), (center, Center(this._meridian))]),
        30 or 33 => ("Lambert_Conformal_Conic_2SP", [(origin, this._trueLatitude), (center, Center(this._meridian)), (first, this._parallel1), (second, this._parallel2)]),
        31 => ("Albers_Conic_Equal_Area", [("latitude_of_center", this._trueLatitude), ("longitude_of_center", Center(this._meridian)), (first, this._parallel1), (second, this._parallel2)]),
        140 => ("Lambert_Azimuthal_Equal_Area", [("latitude_of_center", this._trueLatitude), ("longitude_of_center", Center(this._meridian))]),
        _ => null,
      };
      if (projection is not { } known)
        return null;

      IEnumerable<(string, double)> parameters = [.. known.Parameters, ("false_easting", this._falseEasting), ("false_northing", this._falseNorthing)];
      return $"PROJCS[\"unnamed\",{geographic},PROJECTION[\"{known.Name}\"],{string.Join(',', parameters.Select(static p => $"PARAMETER[\"{p.Item1}\",{Text(p.Item2)}]"))},UNIT[\"metre\",1]]";
    }
  }

  private double _InverseFlattening => this._major == this._minor ? 0 : Math.Round(this._major / (this._major - this._minor), 9);
}
