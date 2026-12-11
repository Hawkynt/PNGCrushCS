using System;
using System.Collections.Generic;

namespace FileFormat.ErdasImagine;

/// <summary>One <c>Eimg_Layer</c> — a band — with its samples and what the file says about it.</summary>
public sealed class ErdasImagineLayer {

  /// <summary>The node name, which is also what GDAL reports as the band's description.</summary>
  public string Name { get; init; } = "";

  public int Width { get; init; }
  public int Height { get; init; }
  public ErdasImagineDataType DataType { get; init; } = ErdasImagineDataType.U8;

  /// <summary><c>layerType</c> "thematic" (classes, usually with a colour table) rather than "athematic" (measurements).</summary>
  public bool Thematic { get; init; }

  public int BlockWidth { get; init; } = 64;
  public int BlockHeight { get; init; } = 64;

  /// <summary>Whether the layer's <c>RasterDMS</c> declares run-length compression.</summary>
  public bool Compressed { get; init; }

  /// <summary>Little-endian samples, row by row, one element per pixel; u1, u2 and u4 widen to a byte each, complex is (re, im).</summary>
  public byte[] Samples { get; init; } = [];

  /// <summary><c>Eimg_NonInitializedValue</c>: the value that marks a pixel as holding no data.</summary>
  public double? NoData { get; init; }

  /// <summary>The <c>Descriptor_Table</c> colour columns, or null where the layer has none.</summary>
  public ErdasImagineColorTable? ColorTable { get; init; }

  /// <summary>The <c>Descriptor_Table</c> <c>Histogram</c> column: one count per bin.</summary>
  public double[]? Histogram { get; init; }

  /// <summary>The <c>Esta_Statistics</c> node.</summary>
  public ErdasImagineStatistics? Statistics { get; init; }

  /// <summary>Reduced-resolution copies, largest first, from <c>Eimg_Layer_SubSample</c> nodes or a <c>.rrd</c> file.</summary>
  public IReadOnlyList<ErdasImagineLayer> Overviews { get; init; } = [];

  /// <summary>One sample as a number; complex samples give their magnitude.</summary>
  public double this[int x, int y] {
    get {
      if ((uint)x >= (uint)this.Width || (uint)y >= (uint)this.Height)
        throw new ArgumentOutOfRangeException(x < 0 || x >= this.Width ? nameof(x) : nameof(y));

      return HfaSamples.ReadElement(this.Samples, this.DataType, y * this.Width + x);
    }
  }
}

/// <summary>A layer's colour table, each component from 0 to 1 as the file stores it.</summary>
public sealed record ErdasImagineColorTable(double[] Red, double[] Green, double[] Blue, double[] Opacity) {

  public int Count => this.Red.Length;

  /// <summary>One component as a byte, scaled the way GDAL scales it (<c>ColorToShort</c>: times 256, clamped).</summary>
  public static byte ToByte(double component) => (byte)Math.Clamp(component * 256.0, 0.0, 255.0);
}

/// <summary>The <c>Esta_Statistics</c> a layer carries.</summary>
public readonly record struct ErdasImagineStatistics(double Minimum, double Maximum, double Mean, double Median, double Mode, double StandardDeviation);
