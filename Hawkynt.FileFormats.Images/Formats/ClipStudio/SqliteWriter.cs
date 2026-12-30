using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.ClipStudio;

/// <summary>Writes an SQLite 3 database in one go: tables, indexes over one column of whole numbers, and their rows.</summary>
/// <remarks>The layout is that of https://www.sqlite.org/fileformat2.html. Rows are numbered from 1 in the order they are added.</remarks>
internal sealed class SqliteWriter {

  private const int _PageSize = 4096;
  private const int _HeaderSize = 100;
  private const byte _IndexInterior = 2;
  private const byte _TableInterior = 5;
  private const byte _IndexLeaf = 10;
  private const byte _TableLeaf = 13;

  /// <summary>The release whose features are used, as SQLite numbers them.</summary>
  private const int _LibraryVersion = 3_008_000;

  private sealed class Table(string name, string sql) {
    public string Name => name;
    public string Sql => sql;
    public string[] Columns { get; } = _ColumnsOf(sql);
    public bool IsNumbered { get; } = sql.Contains("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase);
    public List<object?[]> Rows { get; } = [];
  }

  private sealed record Index(string Name, string Sql, string Table, string Column);

  /// <summary>A page below another one, and the cell content that parts it from the page to its right.</summary>
  private readonly record struct Child(int Page, byte[] Separator);

  private readonly List<Table> _tables = [];
  private readonly List<Index> _indexes = [];
  private readonly List<byte[]> _pages = [];

  /// <summary>Adds a table by its CREATE TABLE statement, which has to be plain: <c>CREATE TABLE Name(Column TYPE …, …)</c>.</summary>
  public void AddTable(string sql) {
    var name = sql["CREATE TABLE ".Length..sql.IndexOf('(')].Trim();
    this._tables.Add(new(name, sql));
  }

  /// <summary>Adds an index by its statement, as in <c>CREATE INDEX 'Name' on Table(Column)</c>.</summary>
  public void AddIndex(string sql) {
    var open = sql.IndexOf('(');
    var words = sql[..open].Split(' ', StringSplitOptions.RemoveEmptyEntries);
    this._indexes.Add(new(words[2].Trim('\''), sql, words[4], sql[(open + 1)..sql.IndexOf(')')].Trim()));
  }

  /// <summary>Adds a row; columns that are not named stay empty.</summary>
  public void AddRow(string table, params ReadOnlySpan<(string Column, object? Value)> values) {
    var target = this._tables.First(t => t.Name == table);
    var row = new object?[target.Columns.Length];
    foreach (var (column, value) in values) {
      var index = Array.IndexOf(target.Columns, column);
      if (index < 0)
        throw new ArgumentException($"The table {table} has no column {column}.", nameof(values));
      row[index] = value;
    }

    target.Rows.Add(row);
  }

  public byte[] ToBytes() {
    this._pages.Clear();
    this._pages.Add(new byte[_PageSize]); // the first page holds the list of tables, which is known last

    List<object?[]> schema = [];
    foreach (var table in this._tables)
      schema.Add(["table", table.Name, table.Name, (long)this._WriteTable(table.Rows), table.Sql]);

    if (this._tables.Any(static t => t.IsNumbered)) {
      var numbers = this._tables.Where(static t => t.IsNumbered && t.Rows.Count > 0).Select(static t => new object?[] { t.Name, (long)t.Rows.Count }).ToList();
      schema.Add(["table", "sqlite_sequence", "sqlite_sequence", (long)this._WriteTable(numbers), "CREATE TABLE sqlite_sequence(name,seq)"]);
    }

    foreach (var index in this._indexes)
      schema.Add(["index", index.Name, index.Table, (long)this._WriteIndex(index), index.Sql]);

    this._WriteTable(schema, isSchema: true);

    var header = this._pages[0].AsSpan();
    "SQLite format 3\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16BigEndian(header[16..], _PageSize);
    header[18] = header[19] = 1; // read and written without a write-ahead log
    header[21] = 64;
    header[22] = header[23] = 32;
    BinaryPrimitives.WriteInt32BigEndian(header[24..], 1); // times changed
    BinaryPrimitives.WriteInt32BigEndian(header[28..], this._pages.Count);
    BinaryPrimitives.WriteInt32BigEndian(header[40..], 1); // times the tables themselves changed
    BinaryPrimitives.WriteInt32BigEndian(header[44..], 4); // format of the list of tables
    BinaryPrimitives.WriteInt32BigEndian(header[56..], 1); // UTF-8
    BinaryPrimitives.WriteInt32BigEndian(header[92..], 1); // the count of pages belongs to change 1
    BinaryPrimitives.WriteInt32BigEndian(header[96..], _LibraryVersion);

    var result = new byte[(long)this._pages.Count * _PageSize];
    for (var i = 0; i < this._pages.Count; ++i)
      this._pages[i].CopyTo(result, (long)i * _PageSize);
    return result;
  }

  private static string[] _ColumnsOf(string sql)
    => [.. sql[(sql.IndexOf('(') + 1)..sql.LastIndexOf(')')].Split(',').Select(static part => part.Trim().Split(' ')[0])];

  private int _WriteTable(List<object?[]> rows, bool isSchema = false) {
    var capacity = _PageSize - (isSchema ? _HeaderSize : 0);
    List<Child> leaves = [];
    List<byte[]> cells = [];
    var used = 8;
    for (var i = 0; i < rows.Count; ++i) {
      var record = _Record(rows[i]);
      var cell = this._Cell(record, _PageSize - 35, [.. _Varint(record.Length), .. _Varint(i + 1)]);
      if (cells.Count > 0 && used + cell.Length + 2 > capacity) {
        leaves.Add(new(this._AddPage(_TableLeaf, cells, 0), [.. _Varint(i)]));
        cells = [];
        used = 8;
      }

      cells.Add(cell);
      used += cell.Length + 2;
    }

    if (leaves.Count == 0)
      return this._AddPage(_TableLeaf, cells, 0, isSchema);

    leaves.Add(new(this._AddPage(_TableLeaf, cells, 0), [.. _Varint(rows.Count)]));
    return this._WriteInterior(leaves, _TableInterior, capacity, isSchema);
  }

  private int _WriteIndex(Index index) {
    var table = this._tables.First(t => t.Name == index.Table);
    var column = Array.IndexOf(table.Columns, index.Column);

    // Rows without a value come first, and equal values in the order of the rows.
    var entries = table.Rows
      .Select((row, i) => (Value: (long?)row[column], Row: (long)i + 1))
      .OrderBy(static e => e.Value ?? long.MinValue).ThenBy(static e => e.Row)
      .Select(static e => _Record([e.Value, e.Row]))
      .Select(static record => (byte[])[.. _Varint(record.Length), .. record]);

    List<Child> leaves = [];
    List<byte[]> cells = [];
    var used = 8;
    foreach (var cell in entries) {
      if (used + cell.Length + 2 > _PageSize) {
        // An entry stands in the tree once, so the one that parts two leaves is in neither.
        var separator = cells[^1];
        cells.RemoveAt(cells.Count - 1);
        leaves.Add(new(this._AddPage(_IndexLeaf, cells, 0), separator));
        cells = [];
        used = 8;
      }

      cells.Add(cell);
      used += cell.Length + 2;
    }

    var last = this._AddPage(_IndexLeaf, cells, 0);
    if (leaves.Count == 0)
      return last;

    leaves.Add(new(last, []));
    return this._WriteInterior(leaves, _IndexInterior, _PageSize, false);
  }

  /// <summary>Puts pages above pages until one is left.</summary>
  private int _WriteInterior(List<Child> children, byte kind, int capacity, bool isSchema) {
    for (;;) {
      List<Child> parents = [];
      List<byte[]> cells = [];
      var used = 12;
      for (var i = 0; i < children.Count - 1; ++i) {
        var cell = _InteriorCell(children[i]);
        if (used + cell.Length + 2 > capacity) {
          // The child before this one becomes the rightmost of its page.
          cells.RemoveAt(cells.Count - 1);
          parents.Add(new(this._AddPage(kind, cells, children[i - 1].Page), children[i - 1].Separator));
          cells = [];
          used = 12;
        }

        cells.Add(cell);
        used += cell.Length + 2;
      }

      if (parents.Count == 0)
        return this._AddPage(kind, cells, children[^1].Page, isSchema);

      parents.Add(new(this._AddPage(kind, cells, children[^1].Page), children[^1].Separator));
      children = parents;
    }

    static byte[] _InteriorCell(Child child) {
      var result = new byte[4 + child.Separator.Length];
      BinaryPrimitives.WriteInt32BigEndian(result, child.Page);
      child.Separator.CopyTo(result, 4);
      return result;
    }
  }

  /// <summary>Lays out a page and gives its number, which is 1 for the root of the list of tables.</summary>
  private int _AddPage(byte kind, List<byte[]> cells, int rightmost, bool isSchema = false) {
    var page = isSchema ? this._pages[0] : new byte[_PageSize];
    var start = isSchema ? _HeaderSize : 0;
    var isInterior = kind is _TableInterior or _IndexInterior;
    var pointer = start + (isInterior ? 12 : 8);
    var content = _PageSize;
    foreach (var cell in cells) {
      content -= cell.Length;
      cell.CopyTo(page, content);
      BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(pointer), (ushort)content);
      pointer += 2;
    }

    page[start] = kind;
    BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(start + 3), (ushort)cells.Count);
    BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(start + 5), (ushort)content);
    if (isInterior)
      BinaryPrimitives.WriteInt32BigEndian(page.AsSpan(start + 8), rightmost);
    if (isSchema)
      return 1;

    this._pages.Add(page);
    return this._pages.Count;
  }

  /// <summary>Joins a cell's prefix and record, and moves what does not fit to pages of its own.</summary>
  private byte[] _Cell(byte[] record, int most, byte[] prefix) {
    if (record.Length <= most)
      return [.. prefix, .. record];

    const int LEAST = (_PageSize - 12) * 32 / 255 - 23;
    const int PER_PAGE = _PageSize - 4;
    var local = LEAST + (record.Length - LEAST) % PER_PAGE;
    if (local > most)
      local = LEAST;

    var result = new byte[prefix.Length + local + 4];
    prefix.CopyTo(result, 0);
    record.AsSpan(0, local).CopyTo(result.AsSpan(prefix.Length));
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(prefix.Length + local), this._pages.Count + 1);
    for (var offset = local; offset < record.Length; offset += PER_PAGE) {
      var page = new byte[_PageSize];
      var take = Math.Min(PER_PAGE, record.Length - offset);
      record.AsSpan(offset, take).CopyTo(page.AsSpan(4));
      this._pages.Add(page);
      if (offset + take < record.Length)
        BinaryPrimitives.WriteInt32BigEndian(page, this._pages.Count + 1);
    }

    return result;
  }

  private static byte[] _Record(ReadOnlySpan<object?> values) {
    using MemoryStream types = new(), body = new();
    Span<byte> number = stackalloc byte[8];
    foreach (var value in values)
      switch (value) {
        case null:
          types.WriteByte(0);
          break;
        case 0L or 1L:
          types.WriteByte((byte)(8 + (long)value));
          break;
        case long whole:
          var (type, size) = whole switch {
            >= sbyte.MinValue and <= sbyte.MaxValue => (1, 1),
            >= short.MinValue and <= short.MaxValue => (2, 2),
            >= -(1 << 23) and < 1 << 23 => (3, 3),
            >= int.MinValue and <= int.MaxValue => (4, 4),
            >= -(1L << 47) and < 1L << 47 => (5, 6),
            _ => (6, 8)
          };
          types.WriteByte((byte)type);
          BinaryPrimitives.WriteInt64BigEndian(number, whole);
          body.Write(number[(8 - size)..]);
          break;
        case double real:
          types.WriteByte(7);
          BinaryPrimitives.WriteDoubleBigEndian(number, real);
          body.Write(number);
          break;
        case string text:
          var characters = Encoding.UTF8.GetBytes(text);
          types.Write([.. _Varint(13 + 2L * characters.Length)]);
          body.Write(characters);
          break;
        case byte[] bytes:
          types.Write([.. _Varint(12 + 2L * bytes.Length)]);
          body.Write(bytes);
          break;
        default:
          throw new ArgumentException($"A value of the type {value.GetType()} cannot be kept in a database.", nameof(values));
      }

    // The header counts the bytes of its own length.
    var length = types.Length + 1;
    if (length > 127)
      ++length;
    return [.. _Varint(length), .. types.ToArray(), .. body.ToArray()];
  }

  private static List<byte> _Varint(long value) {
    List<byte> result = [(byte)(value & 0x7F)];
    for (value >>= 7; value > 0; value >>= 7)
      result.Insert(0, (byte)(value & 0x7F | 0x80));
    return result;
  }
}
