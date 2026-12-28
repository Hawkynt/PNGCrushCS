using System;
using System.Linq;

namespace FileFormat.NetCdf;

/// <summary>Tells which variables hold the columns' and which the rows' coordinates, by the CF conventions as GDAL reads them.</summary>
internal static class NetCdfAxis {

  public static bool IsLongitude(NetCdfFile file, string name) => _Is(file, name, IsLongitude, "lon", "longitude");

  public static bool IsLatitude(NetCdfFile file, string name) => _Is(file, name, IsLatitude, "lat", "latitude");

  /// <summary>Whether a dimension runs along the columns.</summary>
  public static bool IsHorizontal(NetCdfFile file, string name) => IsLongitude(file, name) || _Is(file, name, _IsProjectedX, "x", "xc");

  /// <summary>Whether a dimension runs along the rows.</summary>
  public static bool IsVertical(NetCdfFile file, string name) => IsLatitude(file, name) || _Is(file, name, _IsProjectedY, "y", "yc");

  public static bool IsLongitude(NetCdfVariable variable)
    => _IsPlace(variable, "longitude", "X", "degrees_east", "degree_east", "degrees_E");

  public static bool IsLatitude(NetCdfVariable variable)
    => _IsPlace(variable, "latitude", "Y", "degrees_north", "degree_north", "degrees_N");

  /// <summary>Whether a variable holds coordinates of any kind.</summary>
  public static bool IsAny(NetCdfVariable variable) => IsLongitude(variable) || IsLatitude(variable) || _IsProjectedX(variable) || _IsProjectedY(variable);

  /// <summary>Only a variable that does not exist is known by its name.</summary>
  private static bool _Is(NetCdfFile file, string name, Func<NetCdfVariable, bool> isKind, params string[] names)
    => file.Variable(name) is { } variable ? isKind(variable) : names.Contains(name, StringComparer.OrdinalIgnoreCase);

  private static bool _IsPlace(NetCdfVariable variable, string name, string axis, params string[] units)
    => (units.Any(u => variable.Says("units", u)) || variable.Says("standard_name", name) || variable.Says("axis", axis) || variable.Says("long_name", name))
      && !variable.Says("units", "m") && !variable.Says("units", "1");

  private static bool _IsProjectedX(NetCdfVariable variable) => _IsProjected(variable, "projection_x_coordinate", "X");

  private static bool _IsProjectedY(NetCdfVariable variable) => _IsProjected(variable, "projection_y_coordinate", "Y");

  private static bool _IsProjected(NetCdfVariable variable, string name, string axis)
    => (variable.Says("standard_name", name) || variable.Says("axis", axis)) && !variable.Says("units", "1");
}
