namespace FileFormat.JpegXs;

/// <summary>The output curve of a picture (NLT marker).</summary>
/// <param name="Kind">0 linear, 1 quadratic, 2 extended.</param>
/// <param name="Offset">The quadratic curve's output offset.</param>
/// <param name="Threshold1">Where the extended curve turns from its lower square to its line.</param>
/// <param name="Threshold2">Where the extended curve turns from its line to its upper square.</param>
/// <param name="Exponent">The slope exponent of the extended curve.</param>
internal readonly record struct JpegXsCurve(int Kind, int Offset = 0, uint Threshold1 = 0, uint Threshold2 = 0, int Exponent = 0);
