using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FileFormat.Fits;

/// <summary>A read-only view of a FITS BINTABLE extension: its columns, its fixed-width rows and its heap.</summary>
/// <remarks>
/// Only what the tiled image compression convention needs is read: scalar numeric cells and the
/// variable-length array descriptors <c>P</c> (two 32-bit integers) and <c>Q</c> (two 64-bit
/// integers) that point into the heap. Every offset is checked against the payload before it is
/// used, so a corrupt descriptor cannot address memory outside the table.
/// </remarks>
internal sealed class FitsBinaryTable {

  /// <summary>One column of the table.</summary>
  /// <param name="Name">The TTYPEn value, upper-cased; empty when the column has none.</param>
  /// <param name="Type">The data type letter of TFORMn (for P/Q columns, the element type of the array).</param>
  /// <param name="Repeat">The repeat count of TFORMn.</param>
  /// <param name="Offset">The byte offset of the column within a row.</param>
  /// <param name="Descriptor"><c>'P'</c> or <c>'Q'</c> for a variable-length array, otherwise <c>'\0'</c>.</param>
  internal sealed record Column(string Name, char Type, long Repeat, int Offset, char Descriptor);

  private readonly byte[] _data;

  internal IReadOnlyList<Column> Columns { get; }
  internal int RowLength { get; }
  internal int RowCount { get; }
  internal long HeapOffset { get; }

  private FitsBinaryTable(byte[] data, IReadOnlyList<Column> columns, int rowLength, int rowCount, long heapOffset) {
    this._data = data;
    this.Columns = columns;
    this.RowLength = rowLength;
    this.RowCount = rowCount;
    this.HeapOffset = heapOffset;
  }

  /// <summary>Reads the column layout of a BINTABLE HDU.</summary>
  internal static FitsBinaryTable Open(IReadOnlyList<FitsKeyword> keywords, long[] axes, long parameterCount, byte[] data) {
    if (axes.Length != 2)
      throw new InvalidDataException("A FITS binary table must have NAXIS = 2.");
    if (axes[0] < 0 || axes[0] > int.MaxValue || axes[1] < 0 || axes[1] > int.MaxValue)
      throw new InvalidDataException("FITS binary table dimensions are out of range.");

    var rowLength = (int)axes[0];
    var rowCount = (int)axes[1];
    var tableBytes = checked((long)rowLength * rowCount);
    if (tableBytes + parameterCount > data.LongLength)
      throw new InvalidDataException("FITS binary table is shorter than NAXIS1 * NAXIS2 + PCOUNT.");

    var heapOffset = FitsKeywords.GetLong(keywords, "THEAP") ?? tableBytes;
    if (heapOffset < tableBytes || heapOffset > data.LongLength)
      throw new InvalidDataException("FITS binary table THEAP points outside the data.");

    var fieldCount = FitsKeywords.GetLong(keywords, "TFIELDS") ?? 0;
    if (fieldCount is < 0 or > 999)
      throw new InvalidDataException($"Invalid FITS TFIELDS value {fieldCount}.");

    var columns = new List<Column>((int)fieldCount);
    var offset = 0L;
    for (var i = 1; i <= fieldCount; ++i) {
      var form = FitsKeywords.GetString(keywords, $"TFORM{i}")
                 ?? throw new InvalidDataException($"FITS binary table column {i} has no TFORM.");
      var name = (FitsKeywords.GetString(keywords, $"TTYPE{i}") ?? "").Trim().ToUpperInvariant();
      var (repeat, type, descriptor) = _ParseForm(form);
      var width = descriptor switch {
        'P' => 8L * repeat,
        'Q' => 16L * repeat,
        _ => type == 'X' ? (repeat + 7) / 8 : repeat * _ElementSize(type),
      };
      columns.Add(new Column(name, type, repeat, checked((int)offset), descriptor));
      offset += width;
      if (offset > rowLength)
        throw new InvalidDataException("FITS binary table columns are wider than NAXIS1.");
    }

    return new FitsBinaryTable(data, columns, rowLength, rowCount, heapOffset);
  }

  /// <summary>The column of that name, or <c>null</c>.</summary>
  internal Column? Find(string name) {
    foreach (var column in this.Columns)
      if (column.Name == name)
        return column;
    return null;
  }

  /// <summary>Reads a variable-length array descriptor and returns the slice of the heap it points to.</summary>
  /// <param name="column">A P or Q column.</param>
  /// <param name="row">The zero-based row.</param>
  /// <param name="count">The number of elements in the array.</param>
  /// <returns>The bytes of the array; empty when the descriptor says zero elements.</returns>
  internal ReadOnlySpan<byte> ReadArray(Column column, int row, out long count) {
    var cell = this._Cell(column, row);
    long offset;
    if (column.Descriptor == 'P') {
      count = BinaryPrimitives.ReadUInt32BigEndian(cell);
      offset = BinaryPrimitives.ReadUInt32BigEndian(cell[4..]);
    } else if (column.Descriptor == 'Q') {
      count = BinaryPrimitives.ReadInt64BigEndian(cell);
      offset = BinaryPrimitives.ReadInt64BigEndian(cell[8..]);
    } else
      throw new InvalidDataException($"FITS column {column.Name} is not a variable-length array.");

    if (count < 0 || offset < 0)
      throw new InvalidDataException("FITS variable-length array descriptor is negative.");
    if (count == 0)
      return [];

    var elementSize = column.Type == 'X' ? 1 : _ElementSize(column.Type);
    var length = column.Type == 'X' ? (count + 7) / 8 : count;
    if (length > (this._data.LongLength - this.HeapOffset) / elementSize)
      throw new InvalidDataException("FITS variable-length array is larger than the heap.");
    var bytes = length * elementSize;
    var start = this.HeapOffset + offset;
    if (offset > this._data.LongLength - this.HeapOffset || bytes > this._data.LongLength - start)
      throw new InvalidDataException("FITS variable-length array points outside the heap.");

    return this._data.AsSpan(checked((int)start), checked((int)bytes));
  }

  /// <summary>Reads the first element of a scalar numeric cell as a double.</summary>
  internal double ReadDouble(Column column, int row) {
    if (column.Descriptor != '\0' || column.Repeat < 1)
      throw new InvalidDataException($"FITS column {column.Name} is not a scalar.");
    var cell = this._Cell(column, row);
    return column.Type switch {
      'B' => cell[0],
      'I' => BinaryPrimitives.ReadInt16BigEndian(cell),
      'J' => BinaryPrimitives.ReadInt32BigEndian(cell),
      'K' => BinaryPrimitives.ReadInt64BigEndian(cell),
      'E' => BinaryPrimitives.ReadSingleBigEndian(cell),
      'D' => BinaryPrimitives.ReadDoubleBigEndian(cell),
      _ => throw new InvalidDataException($"FITS column {column.Name} has the non-numeric type {column.Type}."),
    };
  }

  private ReadOnlySpan<byte> _Cell(Column column, int row) {
    if ((uint)row >= (uint)this.RowCount)
      throw new ArgumentOutOfRangeException(nameof(row));
    var start = (long)row * this.RowLength + column.Offset;
    var width = column.Descriptor switch { 'P' => 8, 'Q' => 16, _ => _ElementSize(column.Type) };
    return this._data.AsSpan(checked((int)start), width);
  }

  private static (long Repeat, char Type, char Descriptor) _ParseForm(string form) {
    var text = form.Trim().ToUpperInvariant();
    var index = 0;
    while (index < text.Length && char.IsAsciiDigit(text[index]))
      ++index;
    var repeat = index == 0 ? 1L : long.Parse(text.AsSpan(0, index), NumberStyles.None, CultureInfo.InvariantCulture);
    if (index >= text.Length)
      throw new InvalidDataException($"Invalid FITS TFORM '{form}'.");

    var letter = text[index];
    if (letter is 'P' or 'Q') {
      if (index + 1 >= text.Length)
        throw new InvalidDataException($"Invalid FITS TFORM '{form}'.");
      var element = text[index + 1];
      _ElementSize(element);
      return (repeat, element, letter);
    }

    if (letter != 'X')
      _ElementSize(letter);
    if (repeat > int.MaxValue)
      throw new InvalidDataException($"FITS TFORM '{form}' has an absurd repeat count.");
    return (repeat, letter, '\0');
  }

  private static int _ElementSize(char type) => type switch {
    'L' or 'B' or 'A' or 'X' => 1,
    'I' => 2,
    'J' or 'E' => 4,
    'K' or 'D' or 'C' => 8,
    'M' => 16,
    _ => throw new InvalidDataException($"Unknown FITS binary table data type '{type}'."),
  };
}

/// <summary>Typed lookups in a FITS keyword list.</summary>
internal static class FitsKeywords {

  internal static FitsKeyword? Find(IReadOnlyList<FitsKeyword> keywords, string name) {
    foreach (var keyword in keywords)
      if (string.Equals(keyword.Name, name, StringComparison.OrdinalIgnoreCase))
        return keyword;
    return null;
  }

  internal static string? GetString(IReadOnlyList<FitsKeyword> keywords, string name) => Find(keywords, name)?.Value;

  internal static long? GetLong(IReadOnlyList<FitsKeyword> keywords, string name) {
    var value = GetString(keywords, name);
    if (value == null)
      return null;
    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
      return result;
    // Some writers put integer-valued keywords in floating-point form ("32.0").
    if (double.TryParse(value.Replace('D', 'E'), NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
        && real == Math.Floor(real) && Math.Abs(real) < 9e18)
      return (long)real;
    throw new InvalidDataException($"FITS keyword {name} is not a valid integer.");
  }

  internal static double? GetDouble(IReadOnlyList<FitsKeyword> keywords, string name) {
    var value = GetString(keywords, name);
    if (value == null)
      return null;
    return double.TryParse(value.Replace('D', 'E'), NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
      ? result
      : throw new InvalidDataException($"FITS keyword {name} is not a valid number.");
  }

  internal static bool GetBool(IReadOnlyList<FitsKeyword> keywords, string name)
    => GetString(keywords, name)?.Trim() is "T";
}
