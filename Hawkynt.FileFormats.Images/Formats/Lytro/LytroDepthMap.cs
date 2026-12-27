using System.Collections.Generic;

namespace FileFormat.Lytro;

/// <summary>A Lytro Desktop depth (lambda) or confidence lookup table: a grid of floats, row-major.</summary>
/// <param name="Role">The table-of-contents key naming it — <c>depthLut</c>, <c>depthMap</c> or <c>confidenceMap</c> — or null when it was recognised by size alone.</param>
public sealed record LytroDepthMap(int Width, int Height, IReadOnlyList<float> Values, string? Role = null);

/// <summary>One picture of a block of images, as its <c>metadataArray</c> entry describes it.</summary>
/// <param name="Lambda">The refocus depth of a refocus-stack picture.</param>
/// <param name="X">The horizontal viewpoint of a parallax picture.</param>
/// <param name="Y">The vertical viewpoint of a parallax picture.</param>
public sealed record LytroStackImage(int Width, int Height, double? Lambda, double? X, double? Y);

/// <summary>A Lytro Desktop block of images: an H.264 Annex B stream holding one picture per metadata entry.</summary>
/// <param name="Type">The acceleration type, e.g. <c>com.lytro.acceleration.refocusStack</c> or <c>com.lytro.acceleration.edofParallax</c>.</param>
/// <param name="Stream">The H.264 Annex B byte stream.</param>
public sealed record LytroImageStack(string? Type, byte[] Stream, IReadOnlyList<LytroStackImage> Images);
