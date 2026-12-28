namespace FileFormat.GimpBrushPipe;

/// <summary>One dimension in which the brushes of a pipe are arranged.</summary>
/// <param name="Rank">How many brushes there are along it.</param>
/// <param name="Selection">
/// What picks one of them while painting: <c>incremental</c>, <c>angular</c>, <c>random</c>, <c>velocity</c>,
/// <c>pressure</c>, <c>xtilt</c> or <c>ytilt</c>. GIMP takes any other word for "always the first".
/// </param>
public readonly record struct GimpBrushPipeDimension(int Rank, string Selection);
