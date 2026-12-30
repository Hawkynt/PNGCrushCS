using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Minc;

/// <summary>The voxels of a volume with what makes real values and places of them.</summary>
/// <remarks>
/// Whole numbers stand for real values: the valid range of the stored ones is spread over the range that
/// <c>image-min</c> and <c>image-max</c> give, for all of the volume or for each slice. Fractions, labels, complex
/// numbers and records are what they are. A record of several numbers is seen as a vector.
/// </remarks>
public sealed class MincImage {

  internal delegate double Fetch(ReadOnlySpan<byte> voxel);

  /// <summary>The real values that one end of the valid range stands for, and the dimensions they differ along; none for one value.</summary>
  internal sealed record Limit(double[] Values, int[] Axes);

  private readonly object _lock = new();
  private readonly Limit? _least;
  private readonly Limit? _most;
  private byte[]? _data;
  private (double Slope, double Offset)[]? _factors;
  private (double Lowest, double Highest)? _span;

  /// <param name="name">What the image is called.</param>
  /// <param name="dimensions">Its dimensions, the parts of a record as the last.</param>
  /// <param name="type">What a number is stored as.</param>
  /// <param name="size">How many bytes a voxel has.</param>
  /// <param name="members">Where the numbers of a voxel begin.</param>
  /// <param name="isComplex">Whether the two numbers of a voxel are one complex one.</param>
  /// <param name="fetch">Reads a number.</param>
  /// <param name="source">Reads the voxels.</param>
  /// <param name="validRange">The range of the stored numbers.</param>
  /// <param name="isScaled">Whether the stored numbers stand for others.</param>
  /// <param name="limits">What the ends of the valid range stand for.</param>
  internal MincImage(
    string name, IReadOnlyList<MincDimension> dimensions, MincDataType type, int size, int[] members, bool isComplex, Fetch fetch, Func<byte[]> source,
    (double Lowest, double Highest) validRange, bool isScaled, (Limit? Least, Limit? Most) limits) {
    (this.Name, this.Dimensions, this.DataType, this._size, this._members, this.IsComplex, this._fetch, this._source) = (name, dimensions, type, size, members, isComplex, fetch, source);
    (this.ValidRange, this._isScaled, this._least, this._most) = (validRange, isScaled && !isComplex && !this.IsFraction, limits.Least, limits.Most);
    if (this._isScaled && limits is ({ Axes: { Length: > 0 } one }, { Axes: { Length: > 0 } other }) && !one.SequenceEqual(other))
      throw new NotSupportedException($"The lowest and the highest values of the MINC {name} differ along different dimensions, which is not read.");

    // The parts of a vector belong to a voxel wherever their dimension is.
    var vector = Enumerable.Range(0, dimensions.Count).FirstOrDefault(i => dimensions[i].Name == MincDimension.VECTOR, -1);
    var axes = Enumerable.Range(0, dimensions.Count).Where(i => i != vector).ToArray();
    if (axes.Length == 0)
      (axes, vector) = ([vector], -1);

    this.ColumnAxis = axes[^1];
    this.RowAxis = axes.Length > 1 ? axes[^2] : -1;
    this._channelAxis = vector >= 0 && dimensions[vector].Length == 3 ? vector : -1;
    this._pictureAxes = [.. Enumerable.Range(0, dimensions.Count).Where(i => i != this.ColumnAxis && i != this.RowAxis && i != this._channelAxis)];
    this._steps = new long[dimensions.Count];
    var step = 1L;
    for (var i = dimensions.Count - 1; i >= 0; --i) {
      this._steps[i] = step;
      step = dimensions[i].Length is >= 0 and var length && length <= int.MaxValue / Math.Max(step, 1) ? step * length : throw new NotSupportedException($"The MINC {name} has more voxels than fit into one array.");
    }

    this.Count = (int)step;
    this.Pictures = this.Count == 0 ? 0 : this._pictureAxes.Aggregate(1, (product, i) => product * dimensions[i].Length);
  }

  private readonly int _size;
  private readonly int[] _members;
  private readonly Fetch _fetch;
  private readonly Func<byte[]> _source;
  private readonly bool _isScaled;
  private readonly int _channelAxis;
  private readonly int[] _pictureAxes;
  private readonly long[] _steps;

  /// <summary><c>image</c> for the volume itself; <c>image/1</c> and so on for smaller ones, each half as large as the one before.</summary>
  public string Name { get; }

  /// <summary>The dimensions, the last varying fastest.</summary>
  public IReadOnlyList<MincDimension> Dimensions { get; }

  /// <summary>What a number is stored as.</summary>
  public MincDataType DataType { get; }

  /// <summary>Whether the numbers are complex. <see cref="ReadValues"/> gives their magnitude.</summary>
  public bool IsComplex { get; }

  /// <summary>The stored numbers that count; a voxel outside holds nothing.</summary>
  public (double Lowest, double Highest) ValidRange { get; }

  /// <summary>The names of the labels and the numbers they are stored as; empty where the voxels are none.</summary>
  public IReadOnlyList<(string Name, long Value)> Labels { get; internal init; } = [];

  /// <summary>What the voxels are compressed with, or <c>null</c>.</summary>
  public string? Compression { get; internal init; }

  /// <summary>How many numbers there are, those of vectors counted one by one.</summary>
  public int Count { get; }

  /// <summary>How many columns a picture has: the length of the last dimension.</summary>
  public int Width => this.Dimensions[this.ColumnAxis].Length;

  /// <summary>How many rows a picture has: the length of the last dimension but one.</summary>
  public int Height => this.RowAxis < 0 ? 1 : this.Dimensions[this.RowAxis].Length;

  /// <summary>How many pictures all other dimensions make, the last of them varying fastest.</summary>
  public int Pictures { get; }

  /// <summary>3 where the voxels are vectors of three parts, which are shown as red, green and blue, or else 1.</summary>
  public int Channels => this._channelAxis < 0 ? 1 : 3;

  internal int ColumnAxis { get; }

  internal int RowAxis { get; }

  internal bool IsFraction => this.DataType >= MincDataType.Float16;

  /// <summary>The voxels as the file has them, which is with the high byte first in MINC 1 and mostly the low one in MINC 2.</summary>
  public byte[] Voxels {
    get {
      lock (this._lock) {
        if (this._data != null)
          return this._data;

        var data = this._source();
        var expected = (long)this.Count / (this.IsComplex ? 1 : this._members.Length) * this._size;
        return this._data = data.Length == expected ? data : throw new InvalidDataException($"The MINC {this.Name} has {data.Length} bytes instead of {expected}.");
      }
    }
  }

  // ------------------------------------------------------------------------------------------
  // Values
  // ------------------------------------------------------------------------------------------

  /// <summary>Reads the real values in the order of the file; what is outside the valid range is no number.</summary>
  public double[] ReadValues() {
    var data = this.Voxels;
    var (factors, steps) = (this._Factors, this._FactorSteps());
    var result = new double[this.Count];
    var at = new int[this.Dimensions.Count];
    var factor = 0;
    for (var i = 0; i < result.Length; ++i) {
      result[i] = this._Real(data, i, factors[factor]);
      for (var axis = at.Length - 1; axis >= 0; --axis) {
        factor += steps[axis];
        if (++at[axis] < this.Dimensions[axis].Length)
          break;

        factor -= steps[axis] * at[axis];
        at[axis] = 0;
      }
    }

    return result;
  }

  /// <summary>Reads the real values of a picture row by row.</summary>
  /// <param name="picture">The picture.</param>
  /// <param name="channel">The part of the vectors, 0 where there are none.</param>
  /// <param name="isStored">Whether to give the numbers as they are stored instead.</param>
  internal double[] ReadPicture(int picture, int channel, bool isStored) {
    var result = new double[checked(this.Width * this.Height)];
    this._Visit(picture, channel, isStored, (i, value) => result[i] = value);
    return result;
  }

  private void _Visit(int picture, int channel, bool isStored, Action<int, double> visit) {
    var data = this.Voxels;
    var (factors, steps) = (this._Factors, this._FactorSteps());
    var (start, factor) = (0L, 0);
    void Move(int axis, int index) {
      start += this._steps[axis] * index;
      factor += steps[axis] * index;
    }

    foreach (var (axis, index) in this.IndicesOf(picture))
      Move(axis, index);
    if (this._channelAxis >= 0)
      Move(this._channelAxis, channel);

    var (rowStep, rowFactor) = this.RowAxis < 0 ? (0, 0) : (this._steps[this.RowAxis], steps[this.RowAxis]);
    var (columnStep, columnFactor) = (this._steps[this.ColumnAxis], steps[this.ColumnAxis]);
    for (int row = 0, i = 0; row < this.Height; ++row)
      for (var column = 0; column < this.Width; ++column, ++i) {
        var at = start + row * rowStep + column * columnStep;
        visit(i, this._Real(data, at, isStored ? (1, 0) : factors[factor + row * rowFactor + column * columnFactor]));
      }
  }

  /// <summary>Where along the other dimensions a picture lies.</summary>
  internal IEnumerable<(int Axis, int Index)> IndicesOf(int picture) {
    for (var i = this._pictureAxes.Length - 1; i >= 0; --i) {
      (picture, var index) = Math.DivRem(picture, this.Dimensions[this._pictureAxes[i]].Length);
      yield return (this._pictureAxes[i], index);
    }
  }

  private double _Real(byte[] data, long index, (double Slope, double Offset) factor) {
    if (this.IsComplex) {
      var at = (int)index * this._size;
      return double.Hypot(this._fetch(data.AsSpan(at + this._members[0])), this._fetch(data.AsSpan(at + this._members[1])));
    }

    var (voxel, member) = this._members.Length == 1 ? (index, 0) : Math.DivRem(index, this._members.Length);
    var stored = this._fetch(data.AsSpan((int)voxel * this._size + this._members[member]));

    // Programs leave ranges without any width with fractions they have calculated.
    if ((stored < this.ValidRange.Lowest || stored > this.ValidRange.Highest) && !(this.IsFraction && this.ValidRange.Lowest >= this.ValidRange.Highest))
      return double.NaN;

    // One multiplication and one addition, in this order, so that the values are nibabel's to the last bit.
    return this._isScaled ? stored * factor.Slope + factor.Offset : stored;
  }

  /// <summary>What a stored number is multiplied by, and what is added then, for each slice that has a range of its own.</summary>
  private (double Slope, double Offset)[] _Factors {
    get {
      lock (this._lock)
        return this._factors ??= this._FindFactors();
    }
  }

  private (double Slope, double Offset)[] _FindFactors() {
    if (!this._isScaled)
      return [(1, 0)];

    var result = new (double, double)[Math.Max(this._least?.Values.Length ?? 1, this._most?.Values.Length ?? 1)];
    var (lowest, highest) = this.ValidRange;
    for (var i = 0; i < result.Length; ++i) {
      static double At(Limit? limit, int index, double otherwise) => limit == null ? otherwise : limit.Values[limit.Values.Length == 1 ? 0 : index];
      var (least, most) = (At(this._least, i, 0), At(this._most, i, 1));
      var slope = highest > lowest ? (most - least) / (highest - lowest) : 0;
      result[i] = (slope, least - lowest * slope);
    }

    return result;
  }

  /// <summary>How far it is in the list of factors from one voxel to the next, for each dimension.</summary>
  private int[] _FactorSteps() {
    var result = new int[this.Dimensions.Count];
    var axes = !this._isScaled ? [] : this._least is { Axes.Length: > 0 } least ? least.Axes : this._most?.Axes ?? [];
    var step = 1;
    for (var i = axes.Length - 1; i >= 0; --i) {
      result[axes[i]] = step;
      step *= this.Dimensions[axes[i]].Length;
    }

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // As samples
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether all whole numbers are on the same scale, so that they can be compared as they are stored.</summary>
  private bool _IsUniform => !this.IsComplex && !this.IsFraction && Array.TrueForAll(this._Factors, f => f == this._Factors[0]);

  /// <summary>Whether whole numbers stand for themselves.</summary>
  private bool _IsPlain => this._IsUniform && this._Factors[0] == (1, 0);

  /// <summary>Whether the numbers are shown as bytes.</summary>
  internal bool IsEight => this._IsUniform && (this.ValidRange == (0, byte.MaxValue) || this.DataType == MincDataType.UInt8 && this._IsPlain);

  /// <summary>Whether the numbers are shown as they are stored.</summary>
  internal bool IsDirect => this.IsEight
    || this._IsUniform && this.ValidRange == (0, ushort.MaxValue)
    || this._IsPlain && this.Span is ( >= 0, <= ushort.MaxValue);

  /// <summary>The real values that the darkest and the brightest sample stand for.</summary>
  internal (double Lowest, double Highest) SampleRange {
    get {
      if (!this.IsDirect)
        return this.Span;

      var (slope, offset) = this._Factors[0];
      return (offset, offset + slope * (this.IsEight ? byte.MaxValue : ushort.MaxValue));
    }
  }

  /// <summary>The lowest and the highest real value of the volume; nothing but zeros where there is none.</summary>
  internal (double Lowest, double Highest) Span {
    get {
      if (this._span is { } known)
        return known;

      var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
      for (var picture = 0; picture < this.Pictures; ++picture)
        for (var channel = 0; channel < this.Channels; ++channel)
          this._Visit(picture, channel, false, (_, value) => {
            if (!double.IsFinite(value))
              return;

            lowest = Math.Min(lowest, value);
            highest = Math.Max(highest, value);
          });

      var result = lowest <= highest ? (lowest, highest) : (0, 0);
      this._span = result;
      return result;
    }
  }

  // ------------------------------------------------------------------------------------------
  // Places
  // ------------------------------------------------------------------------------------------

  /// <summary>The matrix that takes a voxel's index along x, y and z to its place in the world, three rows of four numbers.</summary>
  /// <remarks>Direction cosines are brought to length 1, as libminc does. A dimension that is not there counts as one with a step of 1.</remarks>
  public double[,] VoxelToWorld() {
    var result = new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } };
    foreach (var dimension in this.Dimensions) {
      if (dimension.WorldAxis is not (>= 0 and var axis) || dimension.DirectionCosines is not { Count: 3 } cosines)
        continue;

      var length = Math.Sqrt(cosines[0] * cosines[0] + cosines[1] * cosines[1] + cosines[2] * cosines[2]);
      for (var row = 0; row < 3; ++row) {
        var cosine = length > 0 ? cosines[row] / length : cosines[row];
        result[row, axis] = dimension.Step * cosine;
        result[row, 3] += dimension.Start * cosine;
      }
    }

    return result;
  }

  /// <inheritdoc/>
  public override string ToString() => $"{this.Name}: {this.DataType}[{string.Join(',', this.Dimensions.Select(static d => $"{d.Name}={d.Length}"))}]";
}
