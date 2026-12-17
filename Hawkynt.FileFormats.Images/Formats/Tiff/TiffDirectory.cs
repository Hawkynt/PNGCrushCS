using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Tiff;

/// <summary>One image file directory: its tags, read but not yet interpreted.</summary>
/// <remarks>
/// Classic TIFF and BigTIFF differ only in the widths here: a 2-byte entry count, 12-byte entries and
/// 4-byte offsets against an 8-byte count, 20-byte entries and 8-byte offsets. A value that fits in
/// the offset field is stored in it, left-justified; anything longer is stored elsewhere and the
/// field holds where (TIFF 6.0, section 2; BigTIFF proposal, "IFD").
/// </remarks>
internal sealed class TiffDirectory {

  /// <summary>A tag as it stands in the directory: its type, how many values, and where they start.</summary>
  internal readonly record struct Entry(ushort Type, long Count, long ValueOffset);

  private readonly byte[] _data;
  private readonly Dictionary<ushort, Entry> _entries;

  /// <summary>Whether the file is big-endian ("MM").</summary>
  public bool IsBigEndian { get; }

  /// <summary>Where the next directory starts, or 0 at the end of the chain.</summary>
  public long NextOffset { get; }

  private TiffDirectory(byte[] data, bool bigEndian, Dictionary<ushort, Entry> entries, long next) {
    this._data = data;
    this.IsBigEndian = bigEndian;
    this._entries = entries;
    this.NextOffset = next;
  }

  /// <summary>Reads the byte order, the version and where the first directory is.</summary>
  /// <exception cref="InvalidDataException">The data does not start with a TIFF or BigTIFF header.</exception>
  public static (bool BigEndian, bool BigTiff, long FirstOffset) ReadHeader(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      throw new InvalidDataException("Data too small for a valid TIFF file.");

    bool be;
    if (data[0] == 0x49 && data[1] == 0x49)
      be = false;
    else if (data[0] == 0x4D && data[1] == 0x4D)
      be = true;
    else
      throw new InvalidDataException($"Invalid byte order mark: 0x{data[0]:X2}{data[1]:X2}.");

    var version = _U16(data, 2, be);
    if (version == TiffConstants.MagicNumber)
      return (be, false, _U32(data, 4, be));

    if (version != TiffConstants.BigTiffMagicNumber)
      throw new InvalidDataException($"Invalid TIFF magic number: expected {TiffConstants.MagicNumber}, got {version}.");

    if (data.Length < 16 || _U16(data, 4, be) != 8)
      throw new InvalidDataException("This BigTIFF header is truncated or states an offset size other than 8.");

    return (be, true, (long)Math.Min(_U64(data, 8, be), long.MaxValue));
  }

  /// <summary>Reads the directory at the given offset.</summary>
  /// <exception cref="InvalidDataException">The directory does not lie inside the data.</exception>
  public static TiffDirectory Read(byte[] data, long offset, bool bigEndian, bool bigTiff) {
    var countSize = bigTiff ? 8 : 2;
    var entrySize = bigTiff ? 20 : 12;
    var offsetSize = bigTiff ? 8 : 4;
    if (offset <= 0 || offset > data.Length - countSize)
      throw new InvalidDataException($"The directory offset {offset} lies outside the file.");

    var span = data.AsSpan();
    var count = bigTiff ? (long)Math.Min(_U64(span, (int)offset, bigEndian), long.MaxValue) : _U16(span, (int)offset, bigEndian);
    var first = offset + countSize;
    if (count > (data.Length - first) / entrySize)
      throw new InvalidDataException($"The directory at {offset} states {count} entries, more than the file holds.");

    var entries = new Dictionary<ushort, Entry>((int)count);
    for (var i = 0L; i < count; ++i) {
      var at = (int)(first + i * entrySize);
      var tag = _U16(span, at, bigEndian);
      var type = _U16(span, at + 2, bigEndian);
      var values = bigTiff ? (long)Math.Min(_U64(span, at + 4, bigEndian), long.MaxValue) : _U32(span, at + 4, bigEndian);
      var field = at + (bigTiff ? 12 : 8);
      var size = TypeSize(type);

      // An unknown type has no size, so neither its values nor where they are can be told: it is
      // skipped, as the specification asks of a reader.
      if (size == 0 || values < 0)
        continue;

      var total = values * size;
      long valueOffset = total <= offsetSize
        ? field
        : bigTiff ? (long)Math.Min(_U64(span, field, bigEndian), long.MaxValue) : _U32(span, field, bigEndian);

      if (valueOffset < 0 || valueOffset > data.Length || total > data.Length - valueOffset)
        continue;

      // The first entry for a tag wins, as with libtiff, when a broken writer repeats one.
      entries.TryAdd(tag, new(type, values, valueOffset));
    }

    var nextAt = first + count * entrySize;
    long next = 0;
    if (nextAt + offsetSize <= data.Length)
      next = bigTiff ? (long)Math.Min(_U64(span, (int)nextAt, bigEndian), long.MaxValue) : _U32(span, (int)nextAt, bigEndian);

    return new(data, bigEndian, entries, next);
  }

  /// <summary>The size in bytes of one value of a field type, or 0 for one this does not know.</summary>
  public static int TypeSize(ushort type) => type switch {
    1 or 2 or 6 or 7 => 1,     // BYTE, ASCII, SBYTE, UNDEFINED
    3 or 8 => 2,               // SHORT, SSHORT
    4 or 9 or 11 or 13 => 4,   // LONG, SLONG, FLOAT, IFD
    5 or 10 or 12 => 8,        // RATIONAL, SRATIONAL, DOUBLE
    16 or 17 or 18 => 8,       // LONG8, SLONG8, IFD8
    _ => 0,
  };

  /// <summary>Returns the stored entry without allocating its value array or copying the payload.</summary>
  internal Entry? GetEntry(ushort tag) => this._entries.TryGetValue(tag, out var entry) ? entry : null;

  /// <summary>Whether the directory has the tag.</summary>
  public bool Has(ushort tag) => this._entries.ContainsKey(tag);

  /// <summary>The first value of an integer tag, or the fallback when it is absent.</summary>
  public long Get(ushort tag, long fallback) {
    if (!this._entries.TryGetValue(tag, out var entry) || entry.Count < 1)
      return fallback;

    return this._Value(entry, 0);
  }

  /// <summary>Every value of an integer tag, or null when it is absent.</summary>
  public long[]? GetAll(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var entry))
      return null;

    var values = new long[entry.Count];
    for (var i = 0; i < values.Length; ++i)
      values[i] = this._Value(entry, i);

    return values;
  }

  /// <summary>The bytes of a tag as stored, or null when it is absent.</summary>
  public byte[]? GetBytes(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var entry))
      return null;

    return this._data.AsSpan((int)entry.ValueOffset, (int)(entry.Count * TypeSize(entry.Type))).ToArray();
  }

  private long _Value(Entry entry, long index) {
    var span = this._data.AsSpan();
    var at = (int)(entry.ValueOffset + index * TypeSize(entry.Type));
    var be = this.IsBigEndian;
    return entry.Type switch {
      1 or 7 => span[at],
      6 => (sbyte)span[at],
      3 => _U16(span, at, be),
      8 => (short)_U16(span, at, be),
      4 or 13 => _U32(span, at, be),
      9 => (int)_U32(span, at, be),
      16 or 18 => (long)Math.Min(_U64(span, at, be), long.MaxValue),
      17 => (long)_U64(span, at, be),
      _ => 0,
    };
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

  private static uint _U32(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

  private static ulong _U64(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt64BigEndian(data[at..]) : BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
}
