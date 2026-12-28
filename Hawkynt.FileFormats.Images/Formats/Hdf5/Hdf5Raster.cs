using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Hdf5;

/// <summary>What the samples of a raster stand for.</summary>
internal enum Hdf5RasterKind {
  /// <summary>Numbers of whatever meaning, or brightness.</summary>
  Numbers,

  /// <summary>Yes or no.</summary>
  Bitmap,

  /// <summary>Entries of a palette.</summary>
  Indexed,

  /// <summary>Red, green and blue, perhaps with opacity.</summary>
  Color,
}

/// <summary>A dataset, or one member of a compound dataset, seen as a raster.</summary>
/// <remarks>
/// The rules are those of GDAL's HDF5 driver (MIT): the last dimension is the columns, the one before it the rows, and
/// all others make bands; HDF-EOS5 names its dimensions and may have them in another order. An image by the <em>HDF5
/// Image and Palette Specification</em> says itself how its samples are arranged. Beyond GDAL, bytes and words in
/// rows, columns and three or four channels are one colour picture, also where nothing says so.
/// </remarks>
public sealed class Hdf5Raster {

  private readonly int _offset;
  private readonly long[] _lengths;
  private readonly long[] _steps;
  private readonly int _columnAxis;
  private readonly int _rowAxis;
  private readonly bool _isMirrored;
  private readonly bool _isUpsideDown;
  private readonly Hdf5EosField? _field;

  private Hdf5Raster(Hdf5Dataset dataset, _Part part, Hdf5EosField? field) {
    (this.Dataset, this.Type, this._offset, this._field) = (dataset, part.Type, part.Offset, field);
    this.Name = dataset.Path + part.Name;
    this._lengths = [.. dataset.Dimensions!, .. part.Dimensions.Select(static d => (long)d)];
    this._steps = new long[this._lengths.Length];
    var step = 1L;
    for (var i = this._lengths.Length - 1; i >= 0; --i) {
      // Within a value the numbers lie side by side, and the values are as far apart as they are long.
      if (i == dataset.Dimensions!.Count - 1)
        step = dataset.Type.Size;
      else if (i == this._lengths.Length - 1)
        step = part.Type.Size;

      this._steps[i] = step;
      step *= this._lengths[i];
    }

    var rank = this._lengths.Length;
    var channelAxis = -1;
    (this._rowAxis, this._columnAxis) = (rank - 2, rank - 1);
    if (field != null) {
      var (x, y) = (Array.IndexOf(field.Dimensions, "XDim"), Array.IndexOf(field.Dimensions, "YDim"));
      if (field.Dimensions.Length == rank && x >= 0 && y >= 0)
        (this._rowAxis, this._columnAxis) = (y, x);
    } else if (IsImage(dataset)) {
      (this._rowAxis, this._columnAxis, channelAxis) = this._ArrangedAs(dataset.TextOf("INTERLACE_MODE")?.Trim());
      this.Kind = dataset.TextOf("IMAGE_SUBCLASS")?.Trim() switch {
        _ when channelAxis >= 0 => Hdf5RasterKind.Color,
        "IMAGE_BITMAP" => Hdf5RasterKind.Bitmap,
        "IMAGE_GRAYSCALE" => Hdf5RasterKind.Numbers,
        _ => dataset.Attribute("PALETTE")?.References.Length > 0 && !part.Type.IsFraction ? Hdf5RasterKind.Indexed : Hdf5RasterKind.Numbers,
      };
    } else if (rank == 3 && this._lengths[2] is 3 or 4 && this._lengths[0] > 4 && this._lengths[1] > 4 && part.Type is { IsFraction: false, IsSigned: false, Size: <= 2 }) {
      (this._rowAxis, this._columnAxis, channelAxis) = (0, 1, 2);
      this.Kind = Hdf5RasterKind.Color;
    }

    // What h5py makes of truth values.
    if (part.Type is { Class: Hdf5TypeClass.Enumeration, Names: [("FALSE", 0), ("TRUE", 1)] })
      this.Kind = Hdf5RasterKind.Bitmap;

    this.ChannelAxis = channelAxis;
    this.Width = (int)this._lengths[this._columnAxis];
    this.Height = (int)this._lengths[this._rowAxis];
    this.Channels = channelAxis < 0 ? 1 : (int)this._lengths[channelAxis];
    var count = this._lengths.Aggregate(1L, static (product, length) => product * length);
    this.Bands = (int)(count / this.Width / this.Height);
    if (IsImage(dataset) && dataset.TextOf("DISPLAY_ORIGIN")?.Trim() is { } origin)
      (this._isUpsideDown, this._isMirrored) = (origin is "LL" or "LR", origin is "UR" or "LR");
  }

  /// <summary>The dataset.</summary>
  public Hdf5Dataset Dataset { get; }

  /// <summary>The path of the dataset, and behind a point the member where only one is meant.</summary>
  public string Name { get; }

  /// <summary>What a sample is stored as.</summary>
  public Hdf5DataType Type { get; }

  /// <summary>How many columns there are.</summary>
  public int Width { get; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; }

  /// <summary>How many bands all other dimensions make, the last of them varying fastest.</summary>
  public int Bands { get; }

  /// <summary>The value that stands for no data, or <c>null</c>.</summary>
  public double? NoData => this.Dataset.Attribute("_FillValue")?.Number;

  /// <summary>Where the raster lies as GDAL's six terms, or <c>null</c> where nothing says so.</summary>
  public double[]? GeoTransform => this._field?.GeoTransform ?? _ParseTerms(this.Dataset.Attribute("GeoTransform"));

  /// <summary>The coordinate system as well-known text, where the file has it so.</summary>
  public string? CoordinateSystem => this.Dataset.TextOf("spatial_ref");

  internal Hdf5RasterKind Kind { get; }

  internal int ChannelAxis { get; }

  /// <summary>How many channels a picture has.</summary>
  internal int Channels { get; }

  /// <summary>How many pictures the bands make.</summary>
  internal int Pictures => this.Bands / this.Channels;

  /// <summary>How the grid of an HDF-EOS5 file is projected.</summary>
  internal IReadOnlyList<(string Name, string Value)> Projection => this._field?.Projection ?? [];

  internal static bool IsImage(Hdf5Dataset dataset) => dataset.Says("CLASS", "IMAGE");

  /// <summary>Reads the numbers of a band as they are stored, top row first.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public double[] ReadBand(int band) {
    if (band < 0 || band >= this.Bands)
      throw new ArgumentOutOfRangeException(nameof(band), band, $"The dataset {this.Name} has {this.Bands} band(s).");

    var data = this.Dataset.ReadData();
    var start = this._StartOf(band, false);
    var result = new double[checked(this.Width * this.Height)];
    for (int row = 0, to = 0; row < this.Height; ++row)
      for (var column = 0; column < this.Width; ++column)
        result[to++] = this.Type.ReadNumber(data.AsSpan((int)(start + this.PlaceOf(column, row)), this.Type.Size));

    return result;
  }

  /// <summary>Where in the values a picture begins, and a channel of it.</summary>
  internal long StartOf(int picture, int channel) => this._StartOf(picture, true) + (this.ChannelAxis < 0 ? 0 : channel * this._steps[this.ChannelAxis]);

  /// <summary>How far a pixel is from the start of its picture.</summary>
  internal long PlaceOf(int column, int row)
    => (this._isUpsideDown ? this.Height - 1 - row : row) * this._steps[this._rowAxis] + (this._isMirrored ? this.Width - 1 - column : column) * this._steps[this._columnAxis];

  private long _StartOf(long index, bool leavesChannels) {
    long result = this._offset;
    for (var axis = this._lengths.Length - 1; axis >= 0; --axis)
      if (axis != this._columnAxis && axis != this._rowAxis && !(leavesChannels && axis == this.ChannelAxis)) {
        (index, var at) = Math.DivRem(index, this._lengths[axis]);
        result += at * this._steps[axis];
      }

    return result;
  }

  private (int Row, int Column, int Channel) _ArrangedAs(string? mode) {
    var rank = this._lengths.Length;
    if (rank < 3)
      return (rank - 2, rank - 1, -1);

    bool Has(int back) => this._lengths[rank - back] is 3 or 4;
    return mode switch {
      "INTERLACE_PLANE" when Has(3) => (rank - 2, rank - 1, rank - 3),
      "INTERLACE_LINE" when Has(2) => (rank - 3, rank - 1, rank - 2),
      _ when Has(1) => (rank - 3, rank - 2, rank - 1),
      _ when mode == null && Has(3) => (rank - 2, rank - 1, rank - 3),
      _ => (rank - 2, rank - 1, -1),
    };
  }

  private static double[]? _ParseTerms(Hdf5Attribute? attribute) {
    if (attribute == null)
      return null;

    var terms = attribute.Text is { } text
      ? [.. text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(static t => Hdf5Numbers.TryParse(t, out var term) ? term : double.NaN)]
      : attribute.Numbers;
    return terms.Length == 6 && Array.TrueForAll(terms, double.IsFinite) ? terms : null;
  }

  // ------------------------------------------------------------------------------------------
  // Finding rasters
  // ------------------------------------------------------------------------------------------

  /// <summary>Numbers of one type inside every value of a dataset.</summary>
  private sealed record _Part(string Name, int Offset, Hdf5DataType Type, int[] Dimensions);

  /// <summary>As many members as a table may have before it is no picture any more.</summary>
  private const int _MOST_PARTS = 1024;

  /// <summary>The rasters of a file: images that say so first, then everything else with two dimensions.</summary>
  internal static Hdf5Raster[] FindAll(Hdf5Group root) {
    var datasets = root.Descend().OfType<Hdf5Dataset>().Where(static d => !d.Says("CLASS", "PALETTE") && !d.Says("CLASS", "DIMENSION_SCALE")).ToArray();
    var helpers = datasets.SelectMany(static d => d.Attribute(Hdf5File.ALPHA)?.References ?? []).ToHashSet();
    var fields = Hdf5Eos.ReadAll(root);
    return [.. datasets.Where(d => !helpers.Contains(d.Id)).OrderBy(static d => !IsImage(d)).SelectMany(d => Of(d, fields.GetValueOrDefault(d.Path)))];
  }

  /// <summary>Sees a dataset as rasters; there are several where its values have several members.</summary>
  internal static IEnumerable<Hdf5Raster> Of(Hdf5Dataset dataset, Hdf5EosField? field = null) {
    if (dataset.Dimensions is not { Count: > 0 } lengths || lengths.Any(static l => l is <= 0 or > int.MaxValue) || (Int128)dataset.Count * dataset.Type.Size > Array.MaxLength)
      yield break;

    foreach (var part in _PartsOf(dataset.Type, "", 0, []).Take(_MOST_PARTS)) {
      // A list of records is a table, unless a record has a picture in it.
      if (lengths.Count >= 2 || part.Dimensions.Length >= 2)
        yield return new(dataset, part, field);
    }
  }

  private static IEnumerable<_Part> _PartsOf(Hdf5DataType type, string name, int offset, int[] dimensions) {
    switch (type.Class) {
      case Hdf5TypeClass.Array:
        // Numbers in the members of an array of compounds are not side by side.
        return type.Base!.Class is Hdf5TypeClass.Compound or Hdf5TypeClass.Complex ? [] : _PartsOf(type.Base, name, offset, [.. dimensions, .. type.Dimensions]);
      case Hdf5TypeClass.Compound:
        return type.Members.SelectMany(m => _PartsOf(m.Type, $"{name}.{m.Name}", offset + m.Offset, dimensions));
      case Hdf5TypeClass.Complex:
        return [new(name + ".r", offset, type.Base!, dimensions), new(name + ".i", offset + type.Base!.Size, type.Base, dimensions)];
      default:
        return type.IsNumber && (type.IsFraction || type.Precision <= 64) ? [new(name, offset, type, dimensions)] : [];
    }
  }

  /// <inheritdoc/>
  public override string ToString() => $"{this.Name}: {this.Width} x {this.Height} x {this.Bands} {this.Type}";
}
