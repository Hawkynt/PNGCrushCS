namespace FileFormat.JpegXs;

/// <summary>A component of the picture as the component table states it.</summary>
/// <param name="BitDepth">Significant bits of a sample, 8 to 16.</param>
/// <param name="SubsamplingX">Horizontal sub-sampling, 1 or 2.</param>
/// <param name="SubsamplingY">Vertical sub-sampling, 1 or 2.</param>
public readonly record struct JpegXsComponent(int BitDepth, int SubsamplingX = 1, int SubsamplingY = 1);
