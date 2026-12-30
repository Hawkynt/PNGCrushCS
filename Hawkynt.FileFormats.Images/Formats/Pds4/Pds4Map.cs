using System;
using System.Xml.Linq;

namespace FileFormat.Pds4;

/// <summary>Reads where an image lies on its map.</summary>
internal static class Pds4Map {

  /// <summary>The six terms of the map, as GDAL makes them of the label, or <c>null</c> where it has none.</summary>
  public static double[]? GeoTransformOf(XElement product) {
    var planar = Pds4Label.Cartography(product).At("Spatial_Reference_Information", "Horizontal_Coordinate_System_Definition", "Planar");
    var information = planar.At("Planar_Coordinate_Information");
    var corner = planar.At("Geo_Transformation");
    var pixel = information.At("Coordinate_Representation");
    if (corner == null || pixel == null || !information.TextAt("planar_coordinate_encoding_method").IsSame("Coordinate Pair"))
      return null;

    if (_Metres(corner, "upperleft_corner_x") is not { } x || _Metres(corner, "upperleft_corner_y") is not { } y
        || _MetresPerPixel(pixel, "pixel_resolution_x") is not { } across || _MetresPerPixel(pixel, "pixel_resolution_y") is not { } down)
      return null;

    var projection = planar.At("Map_Projection");
    var rotation = projection.TextAt("map_projection_name") is { } name ? _Degrees(projection.At(name.Replace(' ', '_')), "map_projection_rotation") ?? 0 : 0;
    if (rotation == 0)
      return [x, across, 0, y, 0, -down];

    // A quarter turn comes out without a rest.
    var (sin, cos) = rotation == 90 ? (1, 0) : Math.SinCos(rotation / 180 * Math.PI);
    return [cos * x - sin * y, cos * across, sin * down, sin * x + cos * y, sin * across, -cos * down];
  }

  private static double? _Metres(XElement parent, string name) => _Value(parent, name, static unit => unit switch {
    "m" => 1,
    "au" => 149597870700.0,
    "angstrom" => 1e-10,
    "cm" => 1e-2,
    "km" => 1e3,
    "micrometer" => 1e-6,
    "mm" => 1e-3,
    "nm" => 1e-9,
    _ => null,
  });

  private static double? _MetresPerPixel(XElement parent, string name) => _Value(parent, name, static unit => unit switch {
    "m/pixel" => 1,
    "km/pixel" => 1e3,
    "mm/pixel" => 1e-3,
    _ => null,
  });

  private static double? _Degrees(XElement? parent, string name) => _Value(parent, name, static unit => unit switch {
    "deg" => 1,
    "arcmin" => 1.0 / 60,
    "arcsec" => 1.0 / 3600,
    "hr" => 15,
    "mrad" => 180 / Math.PI / 1000,
    "rad" => 180 / Math.PI,
    _ => null,
  });

  /// <summary>A number in the unit the others are in, or <c>null</c> where it is missing or its unit is not known.</summary>
  private static double? _Value(XElement? parent, string name, Func<string, double?> factorOf) {
    if (Pds4Elements.NumberOf(parent.TextAt(name)) is not { } number || !double.IsFinite(number))
      return null;

    return parent.At(name)!.Attribute("unit")?.Value is { } unit ? number * factorOf(unit.Trim().ToLowerInvariant()) : number;
  }
}
