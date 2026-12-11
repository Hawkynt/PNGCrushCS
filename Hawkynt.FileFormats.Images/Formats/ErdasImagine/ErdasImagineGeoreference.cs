namespace FileFormat.ErdasImagine;

/// <summary><c>Eprj_MapInfo</c>: where the picture sits on the map, by the centres of its corner pixels.</summary>
public sealed record ErdasImagineMapInfo(
  string ProjectionName,
  double UpperLeftCenterX,
  double UpperLeftCenterY,
  double LowerRightCenterX,
  double LowerRightCenterY,
  double PixelWidth,
  double PixelHeight,
  string Units);

/// <summary><c>Eprj_ProParameters</c>: the projection, its fifteen parameters and its spheroid.</summary>
public sealed record ErdasImagineProjection(
  int ProjectionType,
  int ProjectionNumber,
  string ExeName,
  string Name,
  int Zone,
  double[] Parameters,
  string SpheroidName,
  double SemiMajorAxis,
  double SemiMinorAxis,
  double EccentricitySquared,
  double Radius);

/// <summary><c>Eprj_Datum</c>: the datum and its seven transformation parameters.</summary>
public sealed record ErdasImagineDatum(string Name, int Type, double[] Parameters, string GridName);
