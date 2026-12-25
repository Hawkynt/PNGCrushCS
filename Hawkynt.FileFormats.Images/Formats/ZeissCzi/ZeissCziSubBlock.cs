using System;
using System.Collections.Generic;

namespace FileFormat.ZeissCzi;

/// <summary>One dimension of a sub-block's directory entry: its letter, start index, logical and stored size.</summary>
/// <param name="Dimension">X, Y, C, Z, T, S, M (mosaic tile index), B, H, I, R or V.</param>
/// <param name="Start">The first index (for X and Y the pixel position in the scene).</param>
/// <param name="Size">The logical extent.</param>
/// <param name="StoredSize">The stored extent; smaller than <paramref name="Size"/> in a pyramid sub-block.</param>
public sealed record ZeissCziDimension(string Dimension, int Start, int Size, int StoredSize);

/// <summary>A ZISRAWSUBBLOCK: one tile of one plane, with its directory entry and still-encoded data.</summary>
public sealed class ZeissCziSubBlock {

  /// <summary>libCZI's pixel type: 0 Gray8, 1 Gray16, 2 Gray32Float, 3 Bgr24, 4 Bgr48, 8 Bgr96Float, 9 Bgra32, 10 Gray64ComplexFloat, 11 Bgr192ComplexFloat, 12 Gray32, 13 Gray64.</summary>
  public int PixelType { get; init; }

  /// <summary>0 uncompressed, 1 JPEG, 2 LZW, 4 JPEG XR, 5 zstd, 6 zstd with header (optionally hi/lo byte packed).</summary>
  public int Compression { get; init; }

  /// <summary>0 none, 1 single-sub-block pyramid, 2 multi-sub-block pyramid.</summary>
  public int PyramidType { get; init; }

  public IReadOnlyList<ZeissCziDimension> Dimensions { get; init; } = [];

  /// <summary>The sub-block's XML metadata, if any.</summary>
  public string Metadata { get; init; } = string.Empty;

  /// <summary>The pixel data as stored.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The dimension with this letter, or <see langword="null"/>.</summary>
  public ZeissCziDimension? Dimension(string name) {
    foreach (var dimension in this.Dimensions)
      if (dimension.Dimension == name)
        return dimension;
    return null;
  }

  /// <summary>Whether this sub-block holds full-resolution pixels (stored size equals logical size in X and Y).</summary>
  public bool IsFullResolution
    => this.Dimension("X") is { } x && this.Dimension("Y") is { } y && x.Size == x.StoredSize && y.Size == y.StoredSize;

  /// <summary>Bytes per pixel of a pixel type, or 0 for an unknown one.</summary>
  public static int BytesPerPixel(int pixelType) => pixelType switch {
    0 => 1,
    1 => 2,
    2 or 9 or 12 => 4,
    3 => 3,
    4 => 6,
    8 => 12,
    10 or 13 => 8,
    11 => 24,
    _ => 0,
  };

  public static string NameOf(int pixelType) => pixelType switch {
    0 => "Gray8",
    1 => "Gray16",
    2 => "Gray32Float",
    3 => "Bgr24",
    4 => "Bgr48",
    8 => "Bgr96Float",
    9 => "Bgra32",
    10 => "Gray64ComplexFloat",
    11 => "Bgr192ComplexFloat",
    12 => "Gray32",
    13 => "Gray64",
    _ => $"pixel type {pixelType}",
  };
}
