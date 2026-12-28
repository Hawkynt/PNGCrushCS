using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Pds4;

/// <summary>An array of elements that a label describes: an image, a stack of images, or a row of numbers.</summary>
/// <remarks>
/// Two of the axes are the rows and columns of a picture. Every place along the others is a band. An element times
/// <see cref="ScalingFactor"/> plus <see cref="ValueOffset"/> is the value it stands for.
/// </remarks>
public sealed class Pds4Array {

  private readonly byte[] _data;
  private readonly long _start;
  private readonly long _lineStride;
  private readonly long _sampleStride;
  private readonly (int Elements, long Stride)[] _bandAxes;
  private readonly (Pds4SpecialConstant Kind, Int128? Whole, double? Fraction)[] _constants;
  private readonly ulong _mask;

  /// <param name="kind">The name of the element that describes the array.</param>
  /// <param name="dataFileName">The file with the elements.</param>
  /// <param name="data">Its bytes, or <c>null</c> where only the description is wanted.</param>
  /// <param name="offset">Where in it the first element is.</param>
  /// <param name="type">What the elements are.</param>
  /// <param name="axes">The axes, the one with elements side by side last.</param>
  /// <param name="line">Which of them runs down the picture, or -1 where the array is a single row.</param>
  /// <param name="sample">Which of them runs across.</param>
  /// <param name="isBottomUp">Whether the first row is the lowest.</param>
  /// <param name="isRightToLeft">Whether the first column is the rightmost.</param>
  /// <param name="constants">The special constants as the label has them.</param>
  /// <param name="mask">Which bits of a whole number count.</param>
  internal Pds4Array(
    string kind, string dataFileName, byte[]? data, long offset, Pds4DataType type, Pds4Axis[] axes, int line, int sample,
    bool isBottomUp, bool isRightToLeft, IEnumerable<(Pds4SpecialConstant Kind, string Text)> constants, ulong mask) {
    (this.Kind, this.DataFileName, this.Offset, this.DataType, this.Axes) = (kind, dataFileName, offset, type, axes);
    this._data = data ?? [];
    this._mask = mask;
    this._constants = [.. constants.Select(c => (c.Kind, Pds4Elements.IsWhole(type) ? Pds4Elements.WholeOf(c.Text, type) : null, Pds4Elements.IsWhole(type) ? null : Pds4Elements.FractionOf(c.Text, type)))];

    // The count is held against what there is with every axis, so that no label can make it overflow.
    var size = Pds4Elements.SizeOf(type);
    var room = data == null ? long.MaxValue / 64 : Math.Max(0, data.Length - offset);
    var strides = new long[axes.Length];
    Int128 total = size;
    for (var i = axes.Length - 1; i >= 0; --i) {
      strides[i] = (long)total;
      total *= axes[i].Elements;
      if (total > room)
        throw new InvalidDataException(data == null
          ? $"The PDS4 label states an array of {string.Join('x', axes.Select(static a => a.Elements))} elements, more than any file has."
          : $"The PDS4 array is cut off: {string.Join('x', axes.Select(static a => a.Elements))} elements of {size} byte(s) from byte {offset} on, and {dataFileName} has {data.Length} bytes.");
    }

    this.Height = line < 0 ? 1 : axes[line].Elements;
    this.Width = axes[sample].Elements;
    if ((long)this.Width * this.Height > Array.MaxLength / size)
      throw new InvalidDataException($"The PDS4 label states {this.Width}x{this.Height} elements, more than a picture can have.");

    this._lineStride = line < 0 ? 0 : strides[line];
    this._sampleStride = strides[sample];
    this._start = offset;
    if (isBottomUp) {
      this._start += (this.Height - 1) * this._lineStride;
      this._lineStride = -this._lineStride;
    }

    if (isRightToLeft) {
      this._start += (this.Width - 1) * this._sampleStride;
      this._sampleStride = -this._sampleStride;
    }

    var others = Enumerable.Range(0, axes.Length).Where(i => i != line && i != sample).ToArray();
    this._bandAxes = [.. others.Select(i => (axes[i].Elements, strides[i]))];
    var bands = others.Aggregate(1L, (product, i) => product * axes[i].Elements);
    this.Bands = bands <= int.MaxValue ? (int)bands : throw new InvalidDataException($"The PDS4 label states {bands} bands, more than can be counted.");
    this.HasNamedBands = others is [var only] && axes[only].Name.StartsWith("Band", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>What the label calls this kind of array, such as <c>Array_2D_Image</c>.</summary>
  public string Kind { get; }

  /// <summary>The name of the array, or <c>null</c> where it has none.</summary>
  public string? Name { get; internal init; }

  /// <summary>What other parts of the label call the array, or <c>null</c> where it has no such name.</summary>
  public string? LocalIdentifier { get; internal init; }

  /// <summary>The file beside the label that has the elements.</summary>
  public string DataFileName { get; }

  /// <summary>Where in that file the first element is.</summary>
  public long Offset { get; }

  /// <summary>What the elements are.</summary>
  public Pds4DataType DataType { get; }

  /// <summary>The axes, the one along which the elements lie side by side last.</summary>
  public IReadOnlyList<Pds4Axis> Axes { get; }

  /// <summary>How many columns there are.</summary>
  public int Width { get; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; }

  /// <summary>How many bands there are: the product of all axes that are neither rows nor columns.</summary>
  public int Bands { get; }

  /// <summary>The unit of the values, or <c>null</c> where the label states none.</summary>
  public string? Unit { get; internal init; }

  /// <summary>What an element is multiplied by to get the value it stands for.</summary>
  public double ScalingFactor { get; internal init; } = 1;

  /// <summary>What is added to an element, after the multiplication, to get the value it stands for.</summary>
  public double ValueOffset { get; internal init; }

  /// <summary>The bands, counted from 0, that the label names as red, green and blue, or <c>null</c> where it names none.</summary>
  public (int Red, int Green, int Blue)? ColorBands { get; internal init; }

  /// <summary>Whether the bands lie along a single axis that is called so, and not along one of time or anything else.</summary>
  internal bool HasNamedBands { get; }

  /// <summary>The text of the constant that stands for no data, or <c>null</c> where the label has none.</summary>
  internal string? MissingConstant { get; init; }

  /// <summary>Whether the bytes are the grey values of a picture as they are.</summary>
  internal bool IsPlainBytes => this.DataType == Pds4DataType.UnsignedByte && this is { ScalingFactor: 1, ValueOffset: 0 };

  /// <summary>Reads the elements of a band as they are stored, left to right and top row first, the real part of complex ones.</summary>
  /// <param name="band">The band, counted from 0.</param>
  /// <remarks>Whole numbers of 64 bits beyond 2^53 are rounded; <see cref="ReadBandBytes"/> has them exactly.</remarks>
  public double[] ReadBand(int band) => this._Numbers(this._Read(band, null), 0);

  /// <summary>Reads the imaginary part of the elements of a band, which is 0 for any that are not complex.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public double[] ReadImaginaryBand(int band)
    => Pds4Elements.IsComplex(this.DataType) ? this._Numbers(this._Read(band, null), Pds4Elements.PartSizeOf(this.DataType)) : new double[this._Read(band, null).Length / Pds4Elements.SizeOf(this.DataType)];

  /// <summary>Reads the bytes of the elements of a band, left to right and top row first, each with its low byte first.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public byte[] ReadBandBytes(int band) => this._Read(band, null);

  /// <summary>Reads what the elements of a band stand for: a measurement, or one of the special constants of the label.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public Pds4SpecialConstant[] ReadBandKinds(int band) {
    var kinds = new Pds4SpecialConstant[this.Width * this.Height];
    this._Read(band, kinds);
    return kinds;
  }

  /// <summary>Reads the elements of a band, the absolute value of complex ones, and what they stand for.</summary>
  internal (double[] Numbers, Pds4SpecialConstant[] Kinds) ReadForDrawing(int band) {
    var kinds = new Pds4SpecialConstant[this.Width * this.Height];
    var bytes = this._Read(band, kinds);
    var numbers = this._Numbers(bytes, 0);
    if (Pds4Elements.IsComplex(this.DataType)) {
      var imaginary = this._Numbers(bytes, Pds4Elements.PartSizeOf(this.DataType));
      for (var i = 0; i < numbers.Length; ++i)
        numbers[i] = double.Hypot(numbers[i], imaginary[i]);
    }

    return (numbers, kinds);
  }

  private double[] _Numbers(byte[] bytes, int part) {
    var size = Pds4Elements.SizeOf(this.DataType);
    var result = new double[bytes.Length / size];
    for (var i = 0; i < result.Length; ++i)
      result[i] = Pds4Elements.Load(bytes.AsSpan(i * size + part), this.DataType);

    return result;
  }

  private byte[] _Read(int band, Pds4SpecialConstant[]? kinds) {
    if (band < 0 || band >= this.Bands)
      throw new ArgumentOutOfRangeException(nameof(band), band, $"The array has {this.Bands} band(s).");

    var start = this._start;
    for (var i = this._bandAxes.Length - 1; i >= 0; --i) {
      (band, var place) = Math.DivRem(band, this._bandAxes[i].Elements);
      start += place * this._bandAxes[i].Stride;
    }

    var (size, part) = (Pds4Elements.SizeOf(this.DataType), Pds4Elements.PartSizeOf(this.DataType));
    var isReversed = Pds4Elements.IsHighByteFirst(this.DataType);
    var isMasked = this._mask != ulong.MaxValue;
    var result = new byte[this.Width * this.Height * size];
    var at = 0;
    for (var row = 0; row < this.Height; ++row)
      for (var column = 0; column < this.Width; ++column, at += size) {
        var element = result.AsSpan(at, size);
        this._data.AsSpan((int)(start + row * this._lineStride + column * this._sampleStride), size).CopyTo(element);
        if (isReversed) {
          element[..part].Reverse();
          element[part..].Reverse();
        }

        if (kinds == null && !isMasked)
          continue;

        var kind = this._KindOf(element);
        if (kinds != null)
          kinds[at / size] = kind;

        // Special constants are looked for before any bit is taken away.
        if (isMasked && kind == Pds4SpecialConstant.None)
          for (var i = 0; i < size; ++i)
            element[i] &= (byte)(this._mask >> i * 8);
      }

    return result;
  }

  private Pds4SpecialConstant _KindOf(ReadOnlySpan<byte> element) {
    if (this._constants.Length == 0)
      return Pds4SpecialConstant.None;

    if (Pds4Elements.IsWhole(this.DataType)) {
      var whole = Pds4Elements.LoadWhole(element, this.DataType);
      foreach (var constant in this._constants)
        if (constant.Whole == whole)
          return constant.Kind;
    } else {
      var number = Pds4Elements.Load(element, this.DataType);
      foreach (var constant in this._constants)
        if (constant.Fraction is { } value && value.Equals(number))
          return constant.Kind;
    }

    return Pds4SpecialConstant.None;
  }
}
