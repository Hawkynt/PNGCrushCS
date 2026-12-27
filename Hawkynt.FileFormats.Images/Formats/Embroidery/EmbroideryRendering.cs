namespace FileFormat.Embroidery;

/// <summary>Where a format's drawing departs from the plain rule of <see cref="EmbroideryCanvas.Render"/>.</summary>
/// <remarks>
/// Each format is drawn the way its oracle draws it, and the oracles disagree in two places: whether
/// the first stitch after a break is joined to the position before, and whether a stop moves on to
/// the next thread.
/// </remarks>
public sealed record EmbroideryRendering {

  /// <summary>The plain rule: every stitch joined to the one before, a stop keeps the thread.</summary>
  public static EmbroideryRendering Default { get; } = new();

  /// <summary>
  /// pyembroidery's encoder rule (its "trimmed" state, which every format it writes inherits, and so
  /// what the PES it converts a design to draws): the first stitch after a trim, stop, end, colour
  /// change, needle selection or the start marks only its own point.
  /// </summary>
  public static EmbroideryRendering PyEmbroideryEncoder { get; } = new() { CutAfterBreak = true };

  /// <summary>pyembroidery's colour blocks: a stop moves on to the next thread as a colour change does.</summary>
  public static EmbroideryRendering StopAsColorBlock { get; } = new() { StopChangesThread = true };

  /// <summary>Whether the first stitch after a trim, stop, end, colour change, needle selection or the start marks only its own point.</summary>
  public bool CutAfterBreak { get; init; }

  /// <summary>Whether a stop moves on to the next thread, as a colour change does.</summary>
  public bool StopChangesThread { get; init; }
}
