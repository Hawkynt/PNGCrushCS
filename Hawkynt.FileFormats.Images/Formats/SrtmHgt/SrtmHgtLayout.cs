using System;
using System.Collections.Generic;

namespace FileFormat.SrtmHgt;

/// <summary>What a tile's posts are stored as.</summary>
public enum SrtmHgtSampleType {

  /// <summary>Heights in whole metres, signed 16-bit big-endian (<c>.hgt</c>).</summary>
  Int16,

  /// <summary>One byte a post: water masks (<c>.swb</c>, <c>.raw</c>) and counts, which are not heights.</summary>
  Byte,

  /// <summary>Heights in metres with fractions, IEEE 754 single precision big-endian (<c>.hgts</c>).</summary>
  Float32,
}

/// <summary>What a tile lies in.</summary>
public enum SrtmHgtContainer {

  /// <summary>Nothing: the file is the posts.</summary>
  None,

  /// <summary>A gzip stream (<c>.hgt.gz</c>).</summary>
  Gzip,

  /// <summary>A zip archive (<c>.hgt.zip</c>, <c>.raw.zip</c>).</summary>
  Zip,
}

/// <summary>A shape and sample type, which only the size of a file tells.</summary>
internal readonly record struct SrtmHgtLayout(int Width, int Height, SrtmHgtSampleType SampleType) {

  /// <summary>Every layout GDAL's driver takes; no two have the same size.</summary>
  public static readonly IReadOnlyList<SrtmHgtLayout> All = [
    new(1201, 1201, SrtmHgtSampleType.Int16),
    new(1801, 3601, SrtmHgtSampleType.Int16),
    new(3601, 3601, SrtmHgtSampleType.Byte),
    new(3601, 3601, SrtmHgtSampleType.Int16),
    new(3601, 3601, SrtmHgtSampleType.Float32),
    new(7201, 7201, SrtmHgtSampleType.Int16),
  ];

  public int SampleSize => this.SampleType switch {
    SrtmHgtSampleType.Byte => 1,
    SrtmHgtSampleType.Int16 => 2,
    _ => 4,
  };

  /// <summary>The bytes a tile of this layout takes.</summary>
  public int Size => this.Width * this.Height * this.SampleSize;

  /// <summary>The layout of a tile of so many bytes, if there is one.</summary>
  public static SrtmHgtLayout? OfSize(long size) {
    foreach (var layout in All)
      if (layout.Size == size)
        return layout;

    return null;
  }

  /// <summary>Whether tiles come in this shape with these samples.</summary>
  public static bool Exists(int width, int height, SrtmHgtSampleType type) {
    foreach (var layout in All)
      if (layout == new SrtmHgtLayout(width, height, type))
        return true;

    return false;
  }
}
