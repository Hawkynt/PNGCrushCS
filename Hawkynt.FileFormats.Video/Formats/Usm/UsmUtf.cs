using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Usm;

/// <summary>Bounded view of a CRI UTF table, with offsets relative to the table body.</summary>
internal sealed class UsmUtf {
  private readonly ReadOnlyMemory<byte> _body;
  private readonly int _rows, _strings, _binary, _rowWidth;
  private readonly Dictionary<string, _Column> _columns = new(StringComparer.Ordinal);
  private readonly record struct _Column(int Type, int Offset, bool PerRow, bool HasValue);
  internal string Name { get; }
  internal int Count { get; }

  internal UsmUtf(ReadOnlyMemory<byte> payload) {
    var bytes = payload.Span;
    if (bytes.Length < 32 || !bytes[..4].SequenceEqual("@UTF"u8))
      throw new InvalidDataException("USM metadata is not a complete @UTF header.");
    var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
    if (length < 24 || length > bytes.Length - 8)
      throw new InvalidDataException("USM @UTF size exceeds its chunk.");
    this._body = payload.Slice(8, (int)length);
    var body = this._body.Span;
    this._rows = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
    this._strings = _Offset(body[4..], body.Length);
    this._binary = _Offset(body[8..], body.Length);
    this._rowWidth = BinaryPrimitives.ReadUInt16BigEndian(body[18..]);
    this.Count = _Offset(body[20..], int.MaxValue);
    if (this._rows < 24 || this._rows > this._strings || this._strings > this._binary
        || (long)this._rowWidth * this.Count > this._strings - this._rows)
      throw new InvalidDataException("USM @UTF row or pool bounds are invalid.");
    this.Name = this._String(BinaryPrimitives.ReadUInt32BigEndian(body[12..]));
    var count = BinaryPrimitives.ReadUInt16BigEndian(body[16..]);
    var at = 24;
    var rowAt = 0;
    for (var i = 0; i < count; ++i) {
      if (at > this._rows - 5)
        throw new InvalidDataException("USM @UTF column descriptor is truncated.");
      var flags = body[at++];
      var name = this._String(BinaryPrimitives.ReadUInt32BigEndian(body[at..]));
      at += 4;
      var type = flags & 15;
      var size = _Width(type);
      var storage = flags & 0xF0;
      _Column column;
      switch (storage) {
        case 0x10:
          column = new(type, 0, false, false);
          break;
        case 0x30:
        case 0x70: // Rare name/default/row combination: the constant takes priority.
          if (at > this._rows - size)
            throw new InvalidDataException("USM @UTF constant is truncated.");
          column = new(type, at, false, true);
          at += size;
          break;
        case 0x50:
          if (rowAt > this._rowWidth - size)
            throw new InvalidDataException("USM @UTF column exceeds row width.");
          column = new(type, rowAt, true, true);
          rowAt += size;
          break;
        default:
          throw new NotSupportedException($"USM @UTF column storage 0x{storage:X2} is unsupported.");
      }
      if (!this._columns.TryAdd(name, column))
        throw new InvalidDataException($"USM @UTF repeats column '{name}'.");
    }
  }

  internal object? Value(string name, int row = 0) {
    if (!this._columns.TryGetValue(name, out var column) || !column.HasValue)
      return null;
    if ((uint)row >= (uint)this.Count)
      throw new InvalidDataException("USM @UTF row index exceeds the table.");
    var at = column.PerRow ? this._rows + row * this._rowWidth + column.Offset : column.Offset;
    var value = this._body.Span[at..];
    return column.Type switch {
      0 => value[0],
      1 => unchecked((sbyte)value[0]),
      2 => BinaryPrimitives.ReadUInt16BigEndian(value),
      3 => BinaryPrimitives.ReadInt16BigEndian(value),
      4 => BinaryPrimitives.ReadUInt32BigEndian(value),
      5 => BinaryPrimitives.ReadInt32BigEndian(value),
      6 => BinaryPrimitives.ReadUInt64BigEndian(value),
      7 => BinaryPrimitives.ReadInt64BigEndian(value),
      8 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(value)),
      9 => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(value)),
      10 => this._String(BinaryPrimitives.ReadUInt32BigEndian(value)),
      11 => this._Blob(value),
      12 => this._body.Slice(at, 16),
      _ => throw new NotSupportedException($"USM @UTF type {column.Type} is unsupported."),
    };
  }

  internal long Number(string name, int row = 0) => this.Value(name, row) switch {
    byte n => n, sbyte n => n, ushort n => n, short n => n, uint n => n, int n => n,
    ulong n when n <= long.MaxValue => (long)n, long n => n, _ => 0,
  };

  private string _String(uint offset) {
    if (offset >= this._binary - this._strings)
      throw new InvalidDataException("USM @UTF string offset exceeds its pool.");
    var bytes = this._body.Span.Slice(this._strings + (int)offset, this._binary - this._strings - (int)offset);
    var end = bytes.IndexOf((byte)0);
    if (end < 0)
      throw new InvalidDataException("USM @UTF string lacks a terminator.");
    return Encoding.UTF8.GetString(bytes[..end]);
  }

  private ReadOnlyMemory<byte> _Blob(ReadOnlySpan<byte> value) {
    var offset = BinaryPrimitives.ReadUInt32BigEndian(value);
    var length = BinaryPrimitives.ReadUInt32BigEndian(value[4..]);
    if ((ulong)offset + length > (uint)(this._body.Length - this._binary))
      throw new InvalidDataException("USM @UTF binary reference exceeds its pool.");
    return this._body.Slice(this._binary + (int)offset, (int)length);
  }

  private static int _Offset(ReadOnlySpan<byte> value, int limit) {
    var offset = BinaryPrimitives.ReadUInt32BigEndian(value);
    return offset <= limit ? (int)offset : throw new InvalidDataException("USM @UTF offset exceeds its bounds.");
  }

  private static int _Width(int type) => type switch {
    0 or 1 => 1, 2 or 3 => 2, 4 or 5 or 8 or 10 => 4, 6 or 7 or 9 or 11 => 8, 12 => 16,
    _ => throw new NotSupportedException($"USM @UTF type {type} is unsupported."),
  };

  // The fixture writer uses numeric per-row columns and optional per-row string names.
  internal static byte[] Write(string name, string[] columns, IReadOnlyList<uint[]> rows, byte[]? types = null, IReadOnlyList<string>? rowNames = null) {
    if (types != null && types.Length != columns.Length)
      throw new ArgumentException("USM @UTF types do not match the column schema.");
    using var strings = new MemoryStream();
    uint AddString(string text) {
      var offset = (uint)strings.Position;
      strings.Write(Encoding.UTF8.GetBytes(text));
      strings.WriteByte(0);
      return offset;
    }
    var nameOffset = AddString(name);
    var names = new uint[columns.Length];
    for (var i = 0; i < names.Length; ++i)
      names[i] = AddString(columns[i]);
    uint[]? rowNameOffsets = null;
    if (rowNames != null) {
      if (rowNames.Count != rows.Count)
        throw new ArgumentException("USM @UTF row names do not match the row count.");
      rowNameOffsets = new uint[rowNames.Count];
      for (var i = 0; i < rowNames.Count; ++i)
        rowNameOffsets[i] = AddString(rowNames[i]);
    }
    var rowsAt = 24 + 5 * columns.Length;
    var rowWidth = 0;
    for (var i = 0; i < columns.Length; ++i)
      rowWidth += _Width(types?[i] ?? 4);
    var stringsAt = checked(rowsAt + rowWidth * rows.Count);
    var binaryAt = checked(stringsAt + (int)strings.Length);
    var result = new byte[checked(8 + binaryAt)];
    "@UTF"u8.CopyTo(result);
    var body = result.AsSpan(8);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)binaryAt);
    BinaryPrimitives.WriteUInt16BigEndian(body[2..], checked((ushort)rowsAt));
    BinaryPrimitives.WriteUInt32BigEndian(body[4..], (uint)stringsAt);
    BinaryPrimitives.WriteUInt32BigEndian(body[8..], (uint)binaryAt);
    BinaryPrimitives.WriteUInt32BigEndian(body[12..], nameOffset);
    BinaryPrimitives.WriteUInt16BigEndian(body[16..], checked((ushort)columns.Length));
    BinaryPrimitives.WriteUInt16BigEndian(body[18..], checked((ushort)rowWidth));
    BinaryPrimitives.WriteUInt32BigEndian(body[20..], (uint)rows.Count);
    for (var i = 0; i < names.Length; ++i) {
      body[24 + i * 5] = (byte)(0x50 | (types?[i] ?? 4));
      BinaryPrimitives.WriteUInt32BigEndian(body[(25 + i * 5)..], names[i]);
    }
    var at = rowsAt;
    for (var rowIndex = 0; rowIndex < rows.Count; ++rowIndex) {
      var row = rows[rowIndex];
      if (row.Length != columns.Length)
        throw new ArgumentException("USM @UTF row does not match the column schema.");
      for (var i = 0; i < row.Length; ++i) {
        var value = types?[i] == 10 && rowNameOffsets != null ? rowNameOffsets[rowIndex] : row[i];
        var width = _Width(types?[i] ?? 4);
        switch (width) {
          case 1: body[at] = checked((byte)value); break;
          case 2: BinaryPrimitives.WriteUInt16BigEndian(body[at..], checked((ushort)value)); break;
          case 4: BinaryPrimitives.WriteUInt32BigEndian(body[at..], value); break;
          case 8: BinaryPrimitives.WriteUInt64BigEndian(body[at..], value); break;
        }
        at += width;
      }
    }
    strings.GetBuffer().AsSpan(0, (int)strings.Length).CopyTo(body[stringsAt..]);
    return result;
  }
}
