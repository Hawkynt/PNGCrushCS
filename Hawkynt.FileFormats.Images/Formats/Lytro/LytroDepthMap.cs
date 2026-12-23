using System.Collections.Generic;

namespace FileFormat.Lytro;

/// <summary>A Lytro Desktop depth (lambda) or confidence lookup table: a grid of floats, row-major.</summary>
public sealed record LytroDepthMap(int Width, int Height, IReadOnlyList<float> Values);
