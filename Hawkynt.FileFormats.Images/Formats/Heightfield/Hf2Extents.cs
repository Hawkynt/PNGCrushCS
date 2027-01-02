namespace FileFormat.Heightfield;

/// <summary>The boundaries of an HF2 heightfield in the real world.</summary>
/// <param name="Unit">0 for degrees, 1 for metres, 2 for imperial feet, 3 for feet of the U.S. survey.</param>
/// <param name="Left">The western boundary.</param>
/// <param name="Right">The eastern boundary.</param>
/// <param name="Bottom">The southern boundary.</param>
/// <param name="Top">The northern boundary.</param>
public readonly record struct Hf2Extents(short Unit, double Left, double Right, double Bottom, double Top);
