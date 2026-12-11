using System;

namespace FileFormat.Basis;

/// <summary>One decoded mip level of one image of a .basis file.</summary>
/// <remarks>
/// Exactly one of <see cref="Rgba"/> (8-bit RGBA, for the LDR formats) and <see cref="RgbaHalf"/>
/// (IEEE half-float RGBA, little-endian, for the HDR formats) is set.
/// </remarks>
public sealed class BasisLevel {
  public int Width { get; init; }
  public int Height { get; init; }
  public byte[]? Rgba { get; init; }
  public byte[]? RgbaHalf { get; init; }

  /// <summary>Whether the level holds high-dynamic-range half floats.</summary>
  public bool IsHdr => this.RgbaHalf != null;
}

/// <summary>One image of a .basis file — a 2D picture, a layer, a cubemap face or a video frame — with its mip chain.</summary>
public sealed class BasisImage {
  public BasisLevel[] Levels { get; init; } = [];
}

/// <summary>A key/value pair of the .basis extended (key/value) section.</summary>
public sealed record BasisKeyValue(string Key, byte[] Value);
