using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Hdf5;

/// <summary>An array of values of one type.</summary>
public sealed class Hdf5Dataset : Hdf5Object {

  /// <summary>How much of a dataset may have no bytes in the file: values nobody wrote, and what compresses to nothing.</summary>
  /// <remarks>Deflate makes at most 1032 bytes of one, so real files stay far within.</remarks>
  private const long _FREE_BYTES = 16L << 20;
  private const long _MOST_PER_STORED_BYTE = 1100;

  /// <summary>What a value is.</summary>
  public required Hdf5DataType Type { get; init; }

  /// <summary>How many values there are along each dimension, the last varying fastest; none for a single value, <c>null</c> where there is no value at all.</summary>
  public IReadOnlyList<long>? Dimensions { get; init; } = [];

  /// <summary>How far each dimension can grow, -1 for without end; <c>null</c> where none can.</summary>
  public IReadOnlyList<long>? MaximumDimensions { get; init; }

  /// <summary>The value of whatever nobody wrote, or <c>null</c> for zeros.</summary>
  public byte[]? FillValue { get; init; }

  /// <summary>Whether whatever nobody wrote is left as it is found, by the word of the file.</summary>
  internal bool IsNeverFilled { get; init; }

  /// <summary>How the values are stored: <c>null</c> in one piece, or in chunks of this size.</summary>
  public IReadOnlyList<long>? ChunkDimensions { get; init; }

  /// <summary>What was done to the chunks before they were stored, first step first.</summary>
  public IReadOnlyList<Hdf5Filter> Filters { get; init; } = [];

  /// <summary>The values, where the dataset was made here.</summary>
  public byte[]? Data { get; init; }

  /// <summary>Where the values are in the file it came from.</summary>
  internal Hdf5Layout? Layout { get; init; }

  /// <summary>How many values there are.</summary>
  public long Count {
    get {
      if (this.Dimensions == null)
        return 0;

      var result = (Int128)1;
      foreach (var length in this.Dimensions)
        result = Int128.Min(result * length, long.MaxValue);

      return (long)result;
    }
  }

  /// <summary>What the values are compressed with, or <c>null</c>.</summary>
  public string? Compression => this.Filters.LastOrDefault(static f => f.IsCompression)?.Title;

  /// <summary>Reads all values as the file has them, one after the other.</summary>
  /// <exception cref="NotSupportedException">They are in another file, are put together from other datasets, or went through a filter that is not known here.</exception>
  public byte[] ReadData() {
    var size = (Int128)this.Count * this.Type.Size;
    if (this.Data != null)
      return this.Data.Length == size ? this.Data : throw new InvalidDataException($"The dataset {this.Path} has {this.Data.Length} bytes instead of {size}.");
    if (this.Layout == null || size == 0 && !this.Layout.HasNoValues)
      return [];
    if (size > Array.MaxLength)
      throw new NotSupportedException($"The dataset {this.Path} has {size} bytes, more than fit into one array.");

    return this.Layout.Read(this, (int)size, (needed, stored) => {
      if (needed > _FREE_BYTES + (Int128)stored * _MOST_PER_STORED_BYTE)
        throw new InvalidDataException($"The dataset {this.Path} is said to need {needed} bytes, and the file has {stored} bytes for it.");
    });
  }
}
