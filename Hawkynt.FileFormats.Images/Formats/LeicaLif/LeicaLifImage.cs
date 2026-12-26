using System;
using System.Collections.Generic;

namespace FileFormat.LeicaLif;

/// <summary>A <c>ChannelDescription</c>: sample type, significant bits and the channel's byte offset in a pixel's memory.</summary>
/// <param name="DataType">0 for unsigned integer samples, 1 for IEEE float.</param>
/// <param name="Resolution">Significant bits per sample, e.g. 8, 12 or 16.</param>
/// <param name="BytesInc">Byte offset of this channel from the start of the image's memory.</param>
/// <param name="ChannelTag">0 grey, 1 red, 2 green, 3 blue.</param>
/// <param name="LutName">The display lookup table's name, e.g. Gray, Green, Red.</param>
public sealed record LeicaLifChannel(int DataType, int Resolution, long BytesInc, int ChannelTag, string LutName) {

  /// <summary>Bytes per sample: the smallest of 1, 2, 4 or 8 that holds <see cref="Resolution"/> bits.</summary>
  public int SampleSize => this.Resolution switch {
    <= 8 => 1,
    <= 16 => 2,
    <= 32 => 4,
    _ => 8,
  };
}

/// <summary>A <c>DimensionDescription</c>: axis id (1 X, 2 Y, 3 Z, 4 T, 5 emission λ, 9 excitation λ, 10 mosaic tile, ...), length and stride.</summary>
public sealed record LeicaLifDimension(int DimId, int Count, long BytesInc, double Origin, double Length, string Unit);

/// <summary>One image element of a LIF (or the single image of a LOF) with its memory block.</summary>
public sealed class LeicaLifImage {

  /// <summary>The element's <c>Name</c>.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>The slash-separated path of element names from the file's root element.</summary>
  public string Path { get; init; } = string.Empty;

  public IReadOnlyList<LeicaLifChannel> Channels { get; init; } = [];
  public IReadOnlyList<LeicaLifDimension> Dimensions { get; init; } = [];

  /// <summary>The <c>MemoryBlockID</c> the element's <c>Memory</c> names.</summary>
  public string MemoryBlockId { get; init; } = string.Empty;

  /// <summary>The image's memory block, laid out by the channels' and dimensions' byte increments.</summary>
  public byte[] Memory { get; init; } = [];

  /// <summary>The image's width: the X dimension, or 1.</summary>
  public int Width => this.Dimension(1)?.Count ?? 1;

  /// <summary>The image's height: the rows' dimension's length, or 1.</summary>
  public int Height => this.RowDimension?.Count ?? 1;

  /// <summary>
  /// The axis the rows step along: Y, or for a line scan without Y (an XZ or XT image) the first axis
  /// after X, so such a scan is one picture rather than a pile of one-row pages.
  /// </summary>
  public LeicaLifDimension? RowDimension {
    get {
      if (this.Dimension(2) is { } y)
        return y;
      foreach (var dimension in this.Dimensions)
        if (dimension.DimId != 1)
          return dimension;
      return null;
    }
  }

  /// <summary>The dimension with this id, or <see langword="null"/>.</summary>
  public LeicaLifDimension? Dimension(int id) {
    foreach (var dimension in this.Dimensions)
      if (dimension.DimId == id)
        return dimension;
    return null;
  }

  /// <summary>Whether the channels are one red, one green and one blue channel of one sample type, shown as one colour page.</summary>
  public bool IsRgb {
    get {
      if (this.Channels.Count != 3)
        return false;

      var tags = 0;
      foreach (var channel in this.Channels) {
        if (channel.ChannelTag is < 1 or > 3 || channel.SampleSize != this.Channels[0].SampleSize || channel.DataType != this.Channels[0].DataType)
          return false;
        tags |= 1 << channel.ChannelTag;
      }

      return tags == 0b1110;
    }
  }

  /// <summary>The axes other than X and the rows' axis, whose index combinations make the image's planes.</summary>
  internal List<LeicaLifDimension> OuterDimensions {
    get {
      var result = new List<LeicaLifDimension>();
      var rows = this.RowDimension;
      foreach (var dimension in this.Dimensions)
        if (dimension.DimId != 1 && !ReferenceEquals(dimension, rows))
          result.Add(dimension);
      return result;
    }
  }

  /// <summary>The number of planes: the product of every axis but X and the rows' axis.</summary>
  public long Planes {
    get {
      long planes = 1;
      foreach (var dimension in this.OuterDimensions)
        planes *= dimension.Count;
      return planes;
    }
  }

  /// <summary>Pages: one per plane, times one per channel unless the channels form an RGB triple.</summary>
  public long Pages => this.Planes * (this.IsRgb ? 1 : Math.Max(1, this.Channels.Count));
}
