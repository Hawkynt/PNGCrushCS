using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.CameraRaw;

/// <summary>One TIFF-style directory of an Olympus file, its entries by tag, read with bounds checks.</summary>
/// <remarks>
/// An ORF is a TIFF except for the word after the byte order — <c>RO</c>, <c>RS</c> or <c>OR</c>
/// where TIFF has 42 — and its maker note, whose directories state offsets relative to the start of
/// the note for the newer headers and relative to the file for the oldest. Every read here checks the
/// bytes are there and throws <see cref="InvalidDataException"/> where they are not, so a damaged
/// header is refused by name instead of reading whatever the out-of-range offset happens to hold.
/// </remarks>
internal sealed class OrfDirectory {

  /// <summary>Where an entry's value is and how it is stored.</summary>
  internal readonly record struct Entry(ushort Type, uint Count, int ValueAt);

  /// <summary>More entries than any Olympus directory holds; a count beyond it is a misread offset.</summary>
  private const int _MaxEntries = 4096;

  private readonly byte[] _data;
  private readonly Dictionary<ushort, Entry> _entries = new();

  /// <summary>Whether the directory's values are little-endian.</summary>
  public bool LittleEndian { get; }

  /// <summary>What offsets stated in this directory are relative to.</summary>
  public int Base { get; }

  /// <summary>Where the next directory of the chain starts, or 0.</summary>
  public int Next { get; }

  /// <param name="data">The whole file.</param>
  /// <param name="offset">Absolute position of the entry count.</param>
  /// <param name="littleEndian">Byte order of the directory.</param>
  /// <param name="baseOffset">What stated offsets are relative to.</param>
  public OrfDirectory(byte[] data, int offset, bool littleEndian, int baseOffset) {
    this._data = data;
    this.LittleEndian = littleEndian;
    this.Base = baseOffset;

    var count = this.U16(offset);
    if (count > _MaxEntries)
      throw new InvalidDataException($"An Olympus directory at {offset} states {count} entries, which no real one holds.");

    this.Check(offset + 2, count * 12 + 4);
    for (var i = 0; i < count; ++i) {
      var at = offset + 2 + i * 12;
      var tag = this.U16(at);
      var type = this.U16(at + 2);
      var items = this.U32(at + 4);
      var size = (long)_TypeSize(type) * items;
      var valueAt = size <= 4 ? at + 8 : (long)baseOffset + this.U32(at + 8);
      if (valueAt < 0 || valueAt > int.MaxValue)
        continue;

      this._entries.TryAdd(tag, new(type, items, (int)valueAt));
    }

    this.Next = (int)Math.Min(int.MaxValue, this.U32(offset + 2 + count * 12));
  }

  /// <summary>Bytes per item of a TIFF field type; unknown types count as one byte.</summary>
  private static int _TypeSize(ushort type) => type switch {
    3 or 8 => 2,
    4 or 9 or 11 or 13 => 4,
    5 or 10 or 12 => 8,
    _ => 1,
  };

  public bool Has(ushort tag) => this._entries.ContainsKey(tag);

  public bool TryGet(ushort tag, out Entry entry) => this._entries.TryGetValue(tag, out entry);

  /// <summary>Item <paramref name="index"/> of an integer entry, or null where the tag is absent or shorter.</summary>
  public uint? Value(ushort tag, int index = 0) {
    if (!this._entries.TryGetValue(tag, out var entry) || index >= entry.Count)
      return null;

    var size = _TypeSize(entry.Type);
    var at = entry.ValueAt + (long)index * size;
    if (at + size > this._data.Length)
      throw new InvalidDataException($"Olympus tag 0x{tag:X4} points past the end of the file.");

    return entry.Type switch {
      1 or 7 => this._data[at],
      6 => (uint)(sbyte)this._data[at],
      3 => this.U16((int)at),
      8 => (uint)(short)this.U16((int)at),
      _ => this.U32((int)at),
    };
  }

  /// <summary>Every item of an integer entry.</summary>
  public uint[] Values(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var entry))
      return [];

    if (entry.Count > 1 << 20)
      throw new InvalidDataException($"Olympus tag 0x{tag:X4} states {entry.Count} values, which no real file holds.");

    var result = new uint[entry.Count];
    for (var i = 0; i < result.Length; ++i)
      result[i] = this.Value(tag, i)!.Value;

    return result;
  }

  /// <summary>An ASCII entry, without its terminator; empty where absent.</summary>
  public string Text(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var entry) || entry.Count == 0)
      return string.Empty;

    var length = (int)Math.Min(entry.Count, 4096);
    if (entry.ValueAt + (long)length > this._data.Length)
      return string.Empty;

    var text = Encoding.ASCII.GetString(this._data, entry.ValueAt, length);
    var end = text.IndexOf('\0');
    return (end < 0 ? text : text[..end]).Trim();
  }

  public ushort U16(int at) {
    this.Check(at, 2);
    return this.LittleEndian
      ? BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(at))
      : BinaryPrimitives.ReadUInt16BigEndian(this._data.AsSpan(at));
  }

  public uint U32(int at) {
    this.Check(at, 4);
    return this.LittleEndian
      ? BinaryPrimitives.ReadUInt32LittleEndian(this._data.AsSpan(at))
      : BinaryPrimitives.ReadUInt32BigEndian(this._data.AsSpan(at));
  }

  private void Check(long at, long length) {
    if (at < 0 || at + length > this._data.Length)
      throw new InvalidDataException("An Olympus directory runs past the end of the file.");
  }
}
