namespace FileFormat.PhotoshopBrush;

/// <summary>One brush of the set: a <see cref="PhotoshopSampledBrush"/> or a <see cref="PhotoshopComputedBrush"/>.</summary>
public abstract record PhotoshopBrushEntry {

  /// <summary>The spacing of brushes made from pictures, the one Photoshop starts with.</summary>
  public const ushort DefaultSpacing = 25;

  /// <summary>
  /// The four bytes versions 1 and 2 start a brush with. Photoshop is said not to go by them; the files at hand number
  /// their brushes with them.
  /// </summary>
  public uint Miscellaneous { get; init; }

  /// <summary>The distance between dabs in percent of the diameter, 0 where it is off. Versions 6 and up have it in their descriptors only.</summary>
  public ushort Spacing { get; init; } = DefaultSpacing;
}
