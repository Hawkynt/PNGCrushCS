using System;
using System.Collections.Generic;

namespace FileFormat.NasaRasterMetafile;

/// <summary>One image of a raster metafile: its header and the pixels of each channel.</summary>
public sealed class NasaRasterImage {

  /// <summary>The X resolution (header word 2).</summary>
  public int Width { get; init; }

  /// <summary>The Y resolution (header word 3).</summary>
  public int Height { get; init; }

  /// <summary>Whether the pixels are colour numbers into <see cref="ColorTable"/> (word 4 = 1) rather than intensities.</summary>
  public bool IsColorTable { get; init; }

  /// <summary>Whether the image is in colour (word 5 = 1) rather than black and white.</summary>
  public bool IsColor { get; init; }

  /// <summary>Bits per colour table entry, 8, 10 or 12 (word 6); 0 for intensity images.</summary>
  public int BitsPerEntry { get; init; }

  /// <summary>Bits per pixel of an intensity image, or the length of the colour table as a power of two (word 8).</summary>
  public int DataBits { get; init; }

  /// <summary>The background colour number or intensity of each channel (words 9 to 24); as many as there are channels.</summary>
  public IReadOnlyList<int> Background { get; init; } = [0];

  /// <summary>The colour table: all red entries, then all green, then all blue; a black-and-white table has one run.</summary>
  public IReadOnlyList<int> ColorTable { get; init; } = [];

  /// <summary>The pixels of each channel (word 7 channels), row after row from the top.</summary>
  public IReadOnlyList<int[]> Channels { get; init; } = [];

  /// <summary>How many entries the colour table has.</summary>
  public int ColorTableLength => this.ColorTable.Count / (this.IsColor ? 3 : 1);

  internal static int CheckedArea(int width, int height) {
    if (width < 1 || height < 1)
      throw new ArgumentException("An image of a raster metafile has at least one pixel.");

    return checked(width * height);
  }
}
