using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace FileFormat.Hdf5;

/// <summary>The heap that groups and objects with many members or attributes keep them in, since version 1.8.</summary>
/// <remarks>
/// A row of blocks whose size doubles every row; objects lie in them one after the other, across an address space of
/// their own. Follows the specification and the library's <c>H5HF*.c</c>.
/// </remarks>
internal sealed class Hdf5FractalHeap {

  private readonly Hdf5Storage _storage;
  private readonly int _sizeOfId;
  private readonly int _sizeOfOffset;
  private readonly int _sizeOfLength;
  private readonly long _hugeTree;
  private readonly int _width;
  private readonly long _firstBlock;
  private readonly long _largestDirect;
  private readonly long _root;
  private readonly int _rows;
  private readonly Hdf5Filter[] _filters = [];
  private readonly long _rootFilteredSize;
  private readonly uint _rootMask;
  private readonly Dictionary<long, byte[]> _blocks = [];

  public Hdf5FractalHeap(Hdf5Storage storage, long address) {
    this._storage = storage;
    var (offsets, lengths) = (storage.SizeOfOffsets, storage.SizeOfLengths);
    var cursor = storage.At(address);
    var start = cursor.Position;
    cursor.Expect("FRHP"u8);
    cursor.Skip(1);
    this._sizeOfId = cursor.Short();
    var sizeOfFilters = cursor.Short();
    cursor.Skip(1);
    var largestObject = cursor.Int();
    cursor.Skip(lengths);
    this._hugeTree = cursor.Address(offsets);
    cursor.Skip(lengths + offsets + 8 * lengths);
    this._width = cursor.Short();
    this._firstBlock = cursor.Length(lengths);
    this._largestDirect = cursor.Length(lengths);
    var bits = cursor.Short();
    cursor.Skip(2);
    this._root = cursor.Address(offsets);
    this._rows = cursor.Short();
    if (sizeOfFilters > 0) {
      this._rootFilteredSize = cursor.Length(lengths);
      this._rootMask = cursor.Int();
      this._filters = Hdf5Filter.ReadAll(new(storage.Data, cursor.Position, Math.Min(sizeOfFilters, cursor.Left)));
      cursor.Skip(sizeOfFilters);
    }

    cursor.Verify(start);
    if (!BitOperations.IsPow2(this._firstBlock) || !BitOperations.IsPow2(this._largestDirect) || !BitOperations.IsPow2(this._width)
        || this._firstBlock > this._largestDirect || bits is 0 or > 64)
      throw new InvalidDataException($"The HDF5 heap at {address} has blocks of {this._firstBlock} to {this._largestDirect} bytes in rows of {this._width}.");

    this._sizeOfOffset = (bits + 7) / 8;
    this._sizeOfLength = Math.Min((BitOperations.Log2((ulong)this._largestDirect) + 7) / 8, BitOperations.Log2(largestObject) / 8 + 1);
  }

  /// <summary>Fetches an object by the identifier others have for it.</summary>
  public byte[] Read(ReadOnlySpan<byte> id) {
    var body = new Hdf5Cursor(id.ToArray());
    var first = body.Byte();
    switch (first >> 4 & 3) {
      case 0: {
        var offset = body.Length(this._sizeOfOffset);
        var length = body.Length(this._sizeOfLength);
        var (block, from) = this._Find(offset);
        return length <= block.Length - (offset - from) ? block.AsSpan((int)(offset - from), (int)length).ToArray() : throw new InvalidDataException("An object runs out of its block in an HDF5 heap.");
      }
      case 1:
        return this._ReadHuge(body);
      case 2: {
        // An identifier with room for more than 16 bytes needs two for the length.
        var length = (this._sizeOfId > 17 ? (first & 15) << 8 | body.Byte() : first & 15) + 1;
        return body.Take(length).ToArray();
      }
      default:
        throw new NotSupportedException("An HDF5 heap has an object of an unknown kind.");
    }
  }

  private byte[] _ReadHuge(Hdf5Cursor id) {
    var (offsets, lengths) = (this._storage.SizeOfOffsets, this._storage.SizeOfLengths);
    var isFiltered = this._filters.Length > 0;
    var isDirect = this._sizeOfId - 1 >= offsets + lengths + (isFiltered ? 4 + lengths : 0);
    if (isDirect)
      return this._ReadHugeRecord(id, isFiltered);

    var number = id.Number(Math.Min(this._sizeOfId - 1, 8));
    foreach (var record in new Hdf5Tree(this._storage, this._hugeTree).Records()) {
      var place = record.Open();
      place.Skip(offsets + lengths + (isFiltered ? 4 + lengths : 0));
      if (place.Number(lengths) == number)
        return this._ReadHugeRecord(record.Open(), isFiltered);
    }

    throw new InvalidDataException($"The HDF5 heap has no large object {number}.");
  }

  private byte[] _ReadHugeRecord(Hdf5Cursor record, bool isFiltered) {
    var address = record.Address(this._storage.SizeOfOffsets);
    var length = record.Length(this._storage.SizeOfLengths);
    var bytes = this._storage.At(address, length).Take(length).ToArray();
    if (!isFiltered)
      return bytes;

    var mask = record.Int();
    return Hdf5Filter.Undo(this._filters, mask, bytes, record.Length(this._storage.SizeOfLengths));
  }

  /// <summary>Finds the block an offset of the heap lies in, and the offset the block begins with.</summary>
  private (byte[] Block, long From) _Find(long offset) {
    if (this._root < 0)
      throw new InvalidDataException("An HDF5 heap without blocks should have an object.");
    if (this._rows == 0)
      return offset < this._firstBlock ? (this._Block(this._root, this._firstBlock, this._rootFilteredSize, this._rootMask), 0) : throw new InvalidDataException("An object lies behind its HDF5 heap.");

    var (offsets, lengths) = (this._storage.SizeOfOffsets, this._storage.SizeOfLengths);
    var directRows = BitOperations.Log2((ulong)this._largestDirect) - BitOperations.Log2((ulong)this._firstBlock) + 2;
    var sizeOfDirect = offsets + (this._filters.Length > 0 ? lengths + 4 : 0);
    var firstRowBits = BitOperations.Log2((ulong)this._firstBlock) + BitOperations.Log2((uint)this._width);
    var (address, rows, from) = (this._root, this._rows, 0L);
    for (;;) {
      var inside = offset - from;
      var row = inside < this._firstBlock * this._width ? 0 : BitOperations.Log2((ulong)inside) - firstRowBits + 1;
      if (row >= rows)
        throw new InvalidDataException("An object lies behind its HDF5 heap.");

      var size = this._firstBlock << Math.Max(0, row - 1);
      var rowStart = row == 0 ? 0 : size * this._width;
      var column = (inside - rowStart) / size;
      from += rowStart + column * size;

      var entries = this._storage.At(address);
      entries.Expect("FHIB"u8);
      entries.Skip(1 + offsets + this._sizeOfOffset);
      entries.Skip(((long)Math.Min(row, directRows) * sizeOfDirect + (long)Math.Max(0, row - directRows) * offsets) * this._width);
      if (row < directRows) {
        entries.Skip(column * sizeOfDirect);
        var block = entries.Address(offsets);
        var (stored, mask) = this._filters.Length > 0 ? (entries.Length(lengths), entries.Int()) : (0, 0);
        return (this._Block(block, size, stored, mask), from);
      }

      entries.Skip(column * offsets);
      address = entries.Address(offsets);
      var childRows = BitOperations.Log2((ulong)size) - firstRowBits + 1;
      if (childRows >= rows)
        throw new InvalidDataException("A block of an HDF5 heap is no smaller than the one it lies in.");

      rows = childRows;
    }
  }

  private byte[] _Block(long address, long size, long stored, uint mask) {
    if (this._blocks.TryGetValue(address, out var result))
      return result;

    if (this._filters.Length > 0)
      result = Hdf5Filter.Undo(this._filters, mask, this._storage.At(address, stored).Take(stored).ToArray(), size);
    else
      result = this._storage.At(address, size).Take(size).ToArray();

    new Hdf5Cursor(result).Expect("FHDB"u8);
    return this._blocks[address] = result;
  }
}
