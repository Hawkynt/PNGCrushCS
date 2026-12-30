using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.LeicaLif;

/// <summary>A <c>ChannelDescription</c>: sample type, significant bits and the channel's byte offset in a pixel's memory.</summary>
/// <param name="DataType">0 for unsigned integer samples, 1 for IEEE float.</param>
/// <param name="Resolution">Significant bits per sample, e.g. 8, 12 or 16.</param>
/// <param name="BytesInc">Byte offset of this channel from the start of the image's memory.</param>
/// <param name="ChannelTag">0 grey, 1 red, 2 green, 3 blue.</param>
/// <param name="LutName">The display lookup table's name, e.g. Gray, Green, Red.</param>
public sealed record LeicaLifChannel(int DataType, int Resolution, long BytesInc, int ChannelTag, string LutName) {

  /// <summary>What was seen in this channel, e.g. <c>Leica/DAPI</c>, or empty.</summary>
  public string DyeName { get; init; } = string.Empty;

  /// <summary>Bytes per sample: the smallest of 1, 2, 4 or 8 that holds <see cref="Resolution"/> bits.</summary>
  public int SampleSize => this.Resolution switch {
    <= 8 => 1,
    <= 16 => 2,
    <= 32 => 4,
    _ => 8,
  };
}

/// <summary>A <c>DimensionDescription</c>: axis id (1 X, 2 Y, 3 Z, 4 T, 5 emission λ, 9 excitation λ, 10 mosaic tile, ...), length and stride.</summary>
/// <param name="Origin">The position of the first element.</param>
/// <param name="Length">The way from the first element to the last.</param>
public sealed record LeicaLifDimension(int DimId, int Count, long BytesInc, double Origin, double Length, string Unit) {

  /// <summary>Where an element lies, in <see cref="Unit"/>.</summary>
  public double PositionOf(int index) => this.Count > 1 ? this.Origin + this.Length * index / (this.Count - 1) : this.Origin;
}

/// <summary>One image element with its memory block.</summary>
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
  public byte[] Memory { get => this._memory; init => this._memory = value; }

  private byte[] _memory = [];

  /// <summary>Gives an image that was read from its description the memory the description was checked against.</summary>
  internal LeicaLifImage Attach(byte[] memory) {
    this._memory = memory;
    return this;
  }

  /// <summary>The XML of the element without its children: settings of the microscope, scaling of the display and the like. Empty for an image that was not read.</summary>
  public string Description { get; init; } = string.Empty;

  /// <summary>When each plane of each channel was taken, in the order of the file, or empty.</summary>
  public IReadOnlyList<DateTime> TimeStamps { get; init; } = [];

  /// <summary>The place of each element of dimension 10, or empty.</summary>
  public IReadOnlyList<LeicaLifTile> Tiles { get; init; } = [];

  /// <summary>The image's width: the X dimension, or 1.</summary>
  public int Width => this.Dimension(1)?.Count ?? 1;

  /// <summary>The image's height: the rows' dimension's length, or 1.</summary>
  public int Height => this.RowDimension?.Count ?? 1;

  /// <summary>
  /// The axis the rows step along: Y, or for a line scan without Y (an XZ or XT image) the first axis
  /// after X, so such a scan is one picture rather than a pile of one-row pages.
  /// </summary>
  public LeicaLifDimension? RowDimension => this.Dimension(2) ?? this.Dimensions.FirstOrDefault(static d => d.DimId != 1);

  /// <summary>The dimension with this id, or <see langword="null"/>.</summary>
  public LeicaLifDimension? Dimension(int id) => this.Dimensions.FirstOrDefault(d => d.DimId == id);

  /// <summary>Whether all channels come as triples of red, green and blue, each shown as one colour page.</summary>
  public bool IsRgb => this.Channels.Count > 0 && this.ChannelGroups.TrueForAll(static g => g.Length == 3);

  /// <summary>The channels of each page of a plane: red, green and blue where three in a row are these and of one sample type, else one.</summary>
  internal List<LeicaLifChannel[]> ChannelGroups {
    get {
      var result = new List<LeicaLifChannel[]>();
      for (var i = 0; i < this.Channels.Count; ++i) {
        var colors = this.Channels.Skip(i).Take(3).OrderBy(static c => c.ChannelTag).ToArray();
        if (colors is [{ ChannelTag: 1 } red, { ChannelTag: 2 } green, { ChannelTag: 3 } blue] && _IsAlike(red, green) && _IsAlike(red, blue)) {
          result.Add(colors);
          i += 2;
        } else
          result.Add([this.Channels[i]]);
      }

      return result;
    }
  }

  private static bool _IsAlike(LeicaLifChannel a, LeicaLifChannel b) => a.SampleSize == b.SampleSize && a.DataType == b.DataType;

  /// <summary>The axes other than X and the rows' axis, whose index combinations make the image's planes.</summary>
  internal List<LeicaLifDimension> OuterDimensions {
    get {
      var rows = this.RowDimension;
      return [.. this.Dimensions.Where(d => d.DimId != 1 && !ReferenceEquals(d, rows))];
    }
  }

  /// <summary>The number of planes: the product of every axis but X and the rows' axis.</summary>
  public long Planes => this.OuterDimensions.Aggregate(1L, static (planes, d) => planes * d.Count);

  /// <summary>Pages: one per plane for each channel, or for each triple of red, green and blue.</summary>
  public long Pages => this.Planes * Math.Max(1, this.ChannelGroups.Count);

  /// <summary>Where a plane begins in the memory: its index spelled out in the outer axes, the first axis fastest.</summary>
  internal long OffsetOf(long plane) {
    var result = 0L;
    foreach (var dimension in this.OuterDimensions) {
      result += plane % dimension.Count * dimension.BytesInc;
      plane /= dimension.Count;
    }

    return result;
  }
}
