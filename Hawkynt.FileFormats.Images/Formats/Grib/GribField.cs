using System;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Grib;

/// <summary>One field: numbers on a grid, all of one parameter, time and level.</summary>
public sealed class GribField {

  /// <summary>How many points a field may have whatever its size: more than the global grids in use, which go up to 6.6 million.</summary>
  private const int _SMALL = 1 << 23;

  private readonly ReadOnlyMemory<byte> _packing;
  private readonly ReadOnlyMemory<byte> _bitmap;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _hasBitmap;

  /// <summary>Makes a field of the sections of a message.</summary>
  /// <param name="message">The message.</param>
  /// <param name="grid">Its grid.</param>
  /// <param name="product">What it holds.</param>
  /// <param name="packing">Section 5 of GRIB 2, or the binary data section of GRIB 1.</param>
  /// <param name="bitmap">The bits that say which points have a number, or <c>null</c>.</param>
  /// <param name="data">The packed numbers of GRIB 2.</param>
  internal GribField(GribMessage message, GribGrid grid, GribProduct product, ReadOnlyMemory<byte> packing, ReadOnlyMemory<byte>? bitmap, ReadOnlyMemory<byte> data) {
    this.Message = message;
    this.Grid = grid;
    this.Product = product;
    this._packing = packing;
    this._hasBitmap = bitmap != null;
    this._bitmap = bitmap ?? default;
    this._data = data;
    this.Packing = message.Edition == 1 ? GribUnpacker1.PackingOf(packing.Span) : GribUnpacker.PackingOf(this.PackingTemplate);
  }

  /// <summary>The message the field is part of.</summary>
  public GribMessage Message { get; }

  /// <summary>The grid.</summary>
  public GribGrid Grid { get; }

  /// <summary>What the numbers are, and when and where they hold.</summary>
  public GribProduct Product { get; }

  /// <summary>How the numbers are packed.</summary>
  public GribPacking Packing { get; }

  /// <summary>How many bits a packed number has; for packing in groups, the first number of a group.</summary>
  public int BitsPerValue => this.Packing switch {
    GribPacking.IeeeFloat => (int)GribNumbers.Unsigned(this._packing.Span, 11, 1) * 32,
    GribPacking.RunLength => (int)GribNumbers.Unsigned(this._packing.Span, 11, 1),
    GribPacking.Unknown => 0,
    _ => (int)GribNumbers.Unsigned(this._packing.Span, this.Message.Edition == 1 ? 10 : 19, 1),
  };

  /// <summary>How the numbers of GRIB 2 are packed, by the number of the template.</summary>
  internal int PackingTemplate => this.Message.Edition == 1 ? -1 : (int)GribNumbers.Unsigned(this._packing.Span, 9, 2);

  /// <summary>Section 1 as it is stored: the identification of GRIB 2, or the product definition of GRIB 1.</summary>
  internal ReadOnlyMemory<byte> Identification { get; init; }

  /// <summary>Section 4 of GRIB 2 as it is stored.</summary>
  internal ReadOnlyMemory<byte> ProductSection { get; init; }

  /// <summary>Section 2 of GRIB 2, which every centre uses in its own way.</summary>
  internal ReadOnlyMemory<byte> LocalSection { get; init; }

  /// <summary>The discipline of GRIB 2.</summary>
  internal int Discipline { get; init; }

  /// <summary>Why the field cannot be shown, or <c>null</c>.</summary>
  public string? Refusal => this.Grid.Refusal ?? (this.Packing switch {
    GribPacking.Spectral => "A GRIB field of spectral coefficients is no grid.",
    GribPacking.Unknown => this.Message.Edition == 1 ? "A GRIB 1 field is packed in a way that is not read." : $"A GRIB field is packed by template 5.{this.PackingTemplate}, which is not read.",
    _ => null,
  });

  /// <summary>Which colour of a picture the field is, where this package has written it as one.</summary>
  internal string? Channel {
    get {
      var text = Encoding.Latin1.GetString(this.LocalSection.Span[Math.Min(5, this.LocalSection.Length)..]);
      return text.StartsWith(GribWriter.ChannelMark, StringComparison.Ordinal) ? text[GribWriter.ChannelMark.Length..].TrimEnd() : null;
    }
  }

  /// <summary>Whether the numbers are whole and between 0 and a limit, as far as the packing tells without unpacking them.</summary>
  internal bool IsWholeUpTo(int limit) {
    if (this.Packing is not (GribPacking.Simple or GribPacking.Png or GribPacking.Jpeg2000 or GribPacking.Ccsds) || this._packing.Length < 12)
      return false;

    var isFirst = this.Message.Edition == 1;
    var scale = isFirst ? GribUnpacker1.ScaleOf(this._packing.Span, GribNumbers.Signed(this.Identification.Span, 26, 2)) : GribUnpacker.ScaleOf(this._packing.Span);
    var bits = this.BitsPerValue;
    return scale is { Reference: >= 0, Decimal: 0 } && (scale.Binary == 0 || bits == 0 && scale.Binary > -32767) && double.IsInteger(scale.Reference) && bits <= 16 && scale.Reference + (1 << bits) - 1 <= limit;
  }

  /// <summary>
  /// Unpacks the numbers in the order in which they are stored, with <see cref="double.NaN"/> where a point has none.
  /// </summary>
  public double[] ReadValues() {
    if (this.Packing is GribPacking.Spectral or GribPacking.Unknown || this.Grid.PointCount == 0)
      throw new NotSupportedException(this.Refusal ?? "A GRIB field has no points.");

    var size = this._packing.Length + this._data.Length + this._bitmap.Length;

    // A few bytes can stand for any number of equal values.
    if (this.Grid.PointCount > Math.Max(_SMALL, 64L * size))
      throw new InvalidDataException($"A GRIB field of {size} bytes states {this.Grid.PointCount} points.");

    var count = (int)this.Grid.PointCount;
    var result = this._ReadPresent(count);

    // GRIB 1 can say in the packing, not in the grid, that every second row runs backwards.
    if (this.Message.Edition == 1 && GribUnpacker1.IsTurning(this._packing.Span)) {
      var runs = this.Grid.LengthsOfRuns();
      for (int run = 0, at = 0; run < runs.Length; at += runs[run++])
        if ((run & 1) != 0)
          result.AsSpan(at, runs[run]).Reverse();
    }

    return result;
  }

  /// <summary>Unpacks the numbers and leaves gaps where the bitmap has none.</summary>
  private double[] _ReadPresent(int count) {
    var runs = this.Grid.LengthsOfRuns();
    if (!this._hasBitmap)
      return this._Unpack(count, runs);

    var bitmap = this._bitmap.Span;
    if ((count + 7L) / 8 > bitmap.Length)
      throw new InvalidDataException($"The bitmap of a GRIB field has {bitmap.Length} bytes for {count} points.");

    var known = 0;
    for (int run = 0, at = 0; run < runs.Length; ++run) {
      var present = 0;
      for (var end = at + runs[run]; at < end; ++at)
        present += bitmap[at >> 3] >> 7 - (at & 7) & 1;

      runs[run] = present;
      known += present;
    }

    var values = this._Unpack(known, runs);
    var result = new double[count];
    for (int i = 0, at = 0; i < count; ++i)
      result[i] = (bitmap[i >> 3] >> 7 - (i & 7) & 1) != 0 ? values[at++] : double.NaN;

    return result;
  }

  private double[] _Unpack(int count, int[] runs) => this.Message.Edition == 1
    ? GribUnpacker1.Unpack(this._packing.Span, GribNumbers.Signed(this.Identification.Span, 26, 2), count, runs)
    : GribUnpacker.Unpack(this._packing.Span, this._data.Span, count);

  /// <summary>
  /// Unpacks the numbers as a picture is laid out: the northernmost row first, each from west to east. The rows of a
  /// reduced grid are stretched to the length of the longest by taking the nearest point.
  /// </summary>
  public double[] ReadRaster() {
    if (this.Refusal is { } refusal)
      throw new NotSupportedException(refusal);

    var values = this.ReadValues();

    // A row of a reduced grid is never far shorter than the longest, so a picture much larger than its points is a mistake.
    if ((long)this.Grid.Width * this.Grid.Height > Math.Max(_SMALL, 16L * values.Length))
      throw new InvalidDataException($"A GRIB grid of {values.Length} points states {this.Grid.Width}x{this.Grid.Height}.");

    return [.. this.Grid.PointsOfPixels().Select(p => p < 0 ? double.NaN : values[p])];
  }
}
