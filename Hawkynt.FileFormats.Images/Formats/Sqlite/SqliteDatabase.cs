using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Sqlite;

/// <summary>One row of a table: whole numbers as <see cref="long"/>, others as <see cref="double"/>, text, bytes or null.</summary>
internal readonly struct SqliteRow(IReadOnlyDictionary<string, int>? columns, object?[] values, long number) {

  /// <summary>The number of the row, or 0 in a table or view that has none.</summary>
  public long Number => number;

  /// <summary>The value of a column, or null where it is empty or the table or the row has no such column.</summary>
  public object? this[string column] => columns == null ? null
    : columns.TryGetValue(column, out var index) ? index < values.Length ? values[index] : null
    : column.Equals("rowid", StringComparison.OrdinalIgnoreCase) ? number
    : null;

  public long Integer(string column, long otherwise = 0) => this[column] switch {
    long whole => whole,
    double real when real is > long.MinValue and < long.MaxValue => (long)real,
    _ => otherwise
  };

  public double Real(string column) => this[column] switch {
    long whole => whole,
    double real => real,
    _ => 0
  };

  public byte[]? Bytes(string column) => this[column] switch {
    byte[] bytes => bytes,
    string text => Encoding.UTF8.GetBytes(text),
    _ => null
  };

  public string? Text(string column) => this[column] switch {
    string text => text,
    byte[] bytes => Encoding.UTF8.GetString(bytes),
    _ => null
  };

  /// <summary>Whether the column holds anything but nothing, zero and empty.</summary>
  public bool IsSet(string column) => this[column] switch {
    null => false,
    long whole => whole != 0,
    double real => real != 0,
    string text => text.Length > 0,
    byte[] bytes => bytes.Length > 0,
    _ => false
  };
}

/// <summary>Reads the tables of an SQLite 3 database that is held in memory: https://www.sqlite.org/fileformat2.html</summary>
/// <remarks>Only whole tables, in the order of their row numbers. Views are read where they are as plain as <see cref="SqliteView"/>
/// asks for. There are no queries, no indexes and no journals.</remarks>
internal sealed class SqliteDatabase {

  private const int _HeaderSize = 100;
  private const int _MaximumViewDepth = 4;
  private const byte _IndexInterior = 2;
  private const byte _TableInterior = 5;
  private const byte _IndexLeaf = 10;
  private const byte _TableLeaf = 13;
  private const int _MaximumColumns = 32767;

  private sealed record Table(int Root, IReadOnlyDictionary<string, int> Columns, int RowNumberColumn, bool HasRowNumbers = true);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _pageSize;
  private readonly int _usableSize;
  private readonly Encoding _encoding;
  private readonly Dictionary<string, Table> _tables = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, string> _views = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The number by which an application marks the databases that are its documents.</summary>
  public uint ApplicationId { get; }

  public SqliteDatabase(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < _HeaderSize || !header.StartsWith("SQLite format 3\0"u8))
      throw new InvalidDataException("This is no SQLite 3 database.");

    var pageSize = BinaryPrimitives.ReadUInt16BigEndian(header[16..]);
    this._pageSize = pageSize == 1 ? 65536 : pageSize;
    this._usableSize = this._pageSize - header[20];
    if (this._pageSize < 512 || (this._pageSize & this._pageSize - 1) != 0 || this._usableSize < 480)
      throw new InvalidDataException($"The database has pages of {this._pageSize} bytes, {this._usableSize} of them in use.");

    this._data = data;
    this.ApplicationId = BinaryPrimitives.ReadUInt32BigEndian(header[68..]);
    this._encoding = BinaryPrimitives.ReadUInt32BigEndian(header[56..]) switch {
      2 => Encoding.Unicode,
      3 => Encoding.BigEndianUnicode,
      _ => Encoding.UTF8
    };

    // The list of all tables has its root on the first page.
    Dictionary<string, int> columns = new() { ["type"] = 0, ["name"] = 1, ["tbl_name"] = 2, ["rootpage"] = 3, ["sql"] = 4 };
    foreach (var row in this._Read(new(1, columns, -1))) {
      if (row.Text("name") is not { } name || row.Text("sql") is not { } sql)
        continue;

      switch (row.Text("type")) {
        case "table" when row.Integer("rootpage") is > 0 and <= int.MaxValue and var root:
          this._tables[name] = _Describe((int)root, sql);
          break;
        case "view":
          this._views[name] = sql;
          break;
      }
    }
  }

  private static Table _Describe(int root, string sql) {
    var schema = new SqliteSchema(sql);

    // Without row numbers, the columns of the key come first in every row.
    var order = schema.HasNoRowNumbers
      ? schema.PrimaryKey.Distinct().Concat(Enumerable.Range(0, schema.Columns.Count).Except(schema.PrimaryKey))
      : Enumerable.Range(0, schema.Columns.Count);
    Dictionary<string, int> columns = new(StringComparer.OrdinalIgnoreCase);
    var place = 0;
    foreach (var column in order)
      columns.TryAdd(schema.Columns[column], place++);

    return new(root, columns, schema.RowNumberColumn, !schema.HasNoRowNumbers);
  }

  public bool HasTable(string name) => this._tables.ContainsKey(name) || this._views.ContainsKey(name);

  /// <summary>All rows of a table or view; none where there is no such table.</summary>
  public IReadOnlyList<SqliteRow> Read(string name) => this._Read(name, 0);

  private IReadOnlyList<SqliteRow> _Read(string name, int depth) {
    if (this._tables.TryGetValue(name, out var table))
      return this._Read(table);
    if (!this._views.TryGetValue(name, out var sql))
      return [];
    if (depth >= _MaximumViewDepth)
      throw new InvalidDataException("The views of the database refer to each other too deeply.");

    return new SqliteView(sql, (other, column) => this._tables.TryGetValue(other, out var t) && t.Columns.ContainsKey(column))
      .Read(other => this._Read(other, depth + 1), this._data.Length);
  }

  private List<SqliteRow> _Read(Table table) {
    List<SqliteRow> result = [];
    var pages = new Stack<int>([table.Root]);
    HashSet<int> seen = [table.Root];
    var (interior, leaf) = table.HasRowNumbers ? (_TableInterior, _TableLeaf) : (_IndexInterior, _IndexLeaf);

    // Damaged pages may name the same bytes over and over; sound ones never hold more than the file does.
    long total = 0;
    while (pages.TryPop(out var number)) {
      var page = this._Page(number);
      var start = number == 1 ? _HeaderSize : 0;
      var kind = page[start];
      if (kind != interior && kind != leaf)
        throw new InvalidDataException($"Page {number} of the database is no part of a table.");

      var count = BinaryPrimitives.ReadUInt16BigEndian(page[(start + 3)..]);
      var pointers = start + (kind == leaf ? 8 : 12);
      if (pointers + 2 * count > this._usableSize)
        throw new InvalidDataException($"Page {number} of the database has more cells than fit on it.");

      int _CellAt(ReadOnlySpan<byte> cells, int index) => BinaryPrimitives.ReadUInt16BigEndian(cells[(pointers + 2 * index)..]);

      if (kind == leaf) {
        for (var i = 0; i < count; ++i)
          _Take(this._ReadCell(page, _CellAt(page, i), seen, table.HasRowNumbers));

        continue;
      }

      // The children go on the stack from the last to the first, so that the first comes off it next.
      _Push(BinaryPrimitives.ReadUInt32BigEndian(page[(start + 8)..]));
      for (var i = count - 1; i >= 0; --i)
        _Push(BinaryPrimitives.ReadUInt32BigEndian(_Slice(page, _CellAt(page, i), 4)));

      // Without row numbers, a page above others holds rows itself, those between what its children hold.
      for (var i = 0; i < count && !table.HasRowNumbers; ++i)
        _Take(this._ReadCell(page, _CellAt(page, i) + 4, seen, false));
    }

    return result;

    void _Take((long Row, byte[] Payload) cell) {
      if ((total += cell.Payload.Length) > this._data.Length)
        throw new InvalidDataException("A table of the database holds more than the whole file.");

      result.Add(new(table.Columns, this._ReadRecord(cell.Payload, table.RowNumberColumn, cell.Row), cell.Row));
    }

    void _Push(uint child) {
      if (child > int.MaxValue || !seen.Add((int)child))
        throw new InvalidDataException($"Page {child} of the database is used twice.");
      pages.Push((int)child);
    }
  }

  private ReadOnlySpan<byte> _Page(int number) {
    var offset = (long)(number - 1) * this._pageSize;
    if (number < 1 || offset + this._pageSize > this._data.Length)
      throw new InvalidDataException($"The database has no page {number}.");
    return this._data.Span.Slice((int)offset, this._pageSize);
  }

  private static ReadOnlySpan<byte> _Slice(ReadOnlySpan<byte> data, int offset, int length)
    => offset >= 0 && length >= 0 && (long)offset + length <= data.Length ? data.Slice(offset, length) : throw new InvalidDataException("The database points outside of a page.");

  private (long Row, byte[] Payload) _ReadCell(ReadOnlySpan<byte> page, int offset, HashSet<int> seen, bool hasRowNumber) {
    var size = _ReadVarint(page, ref offset);
    var row = hasRowNumber ? _ReadVarint(page, ref offset) : 0;
    if (size < 0 || size > this._data.Length)
      throw new InvalidDataException($"A row of the database has {size} bytes.");

    // What does not fit goes to a chain of pages, and the page keeps an amount that fills the last of them.
    var most = hasRowNumber ? this._usableSize - 35 : (this._usableSize - 12) * 64 / 255 - 23;
    var local = (int)size;
    if (size > most) {
      var least = (this._usableSize - 12) * 32 / 255 - 23;
      local = least + (int)((size - least) % (this._usableSize - 4));
      if (local > most)
        local = least;
    }

    var result = new byte[size];
    _Slice(page, offset, local).CopyTo(result);
    if (local == size)
      return (row, result);

    var next = BinaryPrimitives.ReadUInt32BigEndian(_Slice(page, offset + local, 4));
    for (var filled = local; filled < result.Length;) {
      if (next > int.MaxValue || !seen.Add((int)next))
        throw new InvalidDataException($"Page {next} of the database is used twice.");

      var overflow = this._Page((int)next);
      var take = Math.Min(this._usableSize - 4, result.Length - filled);
      overflow.Slice(4, take).CopyTo(result.AsSpan(filled));
      filled += take;
      next = BinaryPrimitives.ReadUInt32BigEndian(overflow);
    }

    return (row, result);
  }

  private object?[] _ReadRecord(byte[] payload, int rowNumberColumn, long rowNumber) {
    ReadOnlySpan<byte> data = payload;
    var position = 0;
    var headerSize = _ReadVarint(data, ref position);
    if (headerSize < position || headerSize > data.Length)
      throw new InvalidDataException("A row of the database has a header that does not fit.");

    var header = data[..(int)headerSize];
    var body = (int)headerSize;
    List<object?> values = [];
    while (position < header.Length) {
      if (values.Count >= _MaximumColumns)
        throw new InvalidDataException("A row of the database has too many columns.");

      var type = _ReadVarint(header, ref position);
      var length = type switch {
        >= 0 and <= 4 => type,
        5 => 6,
        6 or 7 => 8,
        8 or 9 => 0,
        >= 12 => (type - 12) / 2,
        _ => throw new InvalidDataException($"A value of the database has the unknown type {type}.")
      };
      if (length > data.Length - body)
        throw new InvalidDataException("A value of the database is longer than its row.");

      var bytes = data.Slice(body, (int)length);
      body += (int)length;
      values.Add(type switch {
        0 => null,
        7 => BinaryPrimitives.ReadDoubleBigEndian(bytes),
        8 => 0L,
        9 => 1L,
        <= 6 => _ReadInteger(bytes),
        _ when (type & 1) == 0 => bytes.ToArray(),
        _ => this._encoding.GetString(bytes)
      });
    }

    // The column that stands for the number of the row is kept empty.
    if (rowNumberColumn >= 0 && rowNumberColumn < values.Count)
      values[rowNumberColumn] ??= rowNumber;
    return [.. values];
  }

  private static long _ReadInteger(ReadOnlySpan<byte> bytes) {
    long result = (sbyte)bytes[0];
    foreach (var value in bytes[1..])
      result = result << 8 | value;
    return result;
  }

  private static long _ReadVarint(ReadOnlySpan<byte> data, ref int position) {
    ulong result = 0;
    for (var i = 0; i < 9; ++i) {
      if (position < 0 || position >= data.Length)
        throw new InvalidDataException("A number of the database is cut off.");

      var value = data[position++];
      if (i == 8)
        return (long)(result << 8 | value);

      result = result << 7 | (uint)(value & 0x7F);
      if (value < 0x80)
        break;
    }

    return (long)result;
  }
}
