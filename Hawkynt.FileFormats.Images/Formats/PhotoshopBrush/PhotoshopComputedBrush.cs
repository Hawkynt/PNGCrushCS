namespace FileFormat.PhotoshopBrush;

/// <summary>A round brush that Photoshop makes from numbers while painting; the file has no picture of it.</summary>
public sealed record PhotoshopComputedBrush : PhotoshopBrushEntry {

  /// <summary>The diameter in pixels.</summary>
  public ushort Diameter { get; init; }

  /// <summary>The smaller axis in percent of the larger one.</summary>
  public ushort Roundness { get; init; } = 100;

  /// <summary>The angle in degrees.</summary>
  public short Angle { get; init; }

  /// <summary>How sharp the edge is, in percent.</summary>
  public ushort Hardness { get; init; } = 100;
}
