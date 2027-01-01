namespace FileFormat.Ecw;

/// <summary>Where an ECW picture lies on the map.</summary>
/// <param name="OriginX">The x coordinate of the top left corner.</param>
/// <param name="OriginY">The y coordinate of the top left corner.</param>
/// <param name="CellWidth">The width of one pixel.</param>
/// <param name="CellHeight">The height of one pixel, negative where y grows upwards.</param>
/// <param name="Unit">What the sizes are measured in.</param>
/// <param name="Datum">ER Mapper's name of the datum, "RAW" when there is none.</param>
/// <param name="Projection">ER Mapper's name of the projection, "RAW" when there is none.</param>
public sealed record EcwPlace(double OriginX, double OriginY, double CellWidth, double CellHeight, EcwCellUnit Unit, string Datum, string Projection) {

  internal const string Nowhere = "RAW";

  /// <summary>A picture that is not placed anywhere.</summary>
  public static EcwPlace None { get; } = new(0, 0, 1, 1, EcwCellUnit.None, Nowhere, Nowhere);

  /// <summary>The number of the coordinate system in the EPSG registry, or <c>null</c> when the file does not state one.</summary>
  public int? Epsg { get; init; }
}
