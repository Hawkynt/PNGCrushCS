using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace FileFormat.Hdf5;

/// <summary>A version 2 B-tree, whose records lie in its inner nodes too.</summary>
internal sealed class Hdf5Tree {

  private readonly Hdf5Storage _storage;
  private readonly long _nodeSize;
  private readonly int _depth;
  private readonly long _root;
  private readonly int _rootCount;

  public Hdf5Tree(Hdf5Storage storage, long address) {
    this._storage = storage;
    var cursor = storage.At(address);
    var start = cursor.Position;
    cursor.Expect("BTHD"u8);
    cursor.Skip(1);
    this.Type = cursor.Byte();
    this._nodeSize = cursor.Int();
    this.SizeOfRecord = cursor.Short();
    this._depth = cursor.Short();
    cursor.Skip(2);
    this._root = cursor.Address(storage.SizeOfOffsets);
    this._rootCount = cursor.Short();
    cursor.Skip(storage.SizeOfLengths);
    cursor.Verify(start);
    if (this.SizeOfRecord == 0 || this._nodeSize <= 10 + this.SizeOfRecord || this._depth > 32)
      throw new InvalidDataException($"The HDF5 B-tree at {address} has nodes of {this._nodeSize} bytes and {this._depth} levels.");
  }

  public int Type { get; }

  public int SizeOfRecord { get; }

  /// <summary>All records in their order.</summary>
  public IEnumerable<Hdf5Message> Records() {
    if (this._root < 0 || this._rootCount == 0)
      return [];

    // How many bytes the numbers of records take follows from how many could be in a node.
    const int overhead = 10;
    var leafCount = (this._nodeSize - overhead) / this.SizeOfRecord;
    var sizeOfCount = _SizeOf(leafCount);
    var sizesOfTotal = new int[this._depth + 1];
    var total = (Int128)leafCount;
    for (var level = 1; level <= this._depth; ++level) {
      var sizeOfPointer = this._storage.SizeOfOffsets + sizeOfCount + sizesOfTotal[level - 1];
      var count = (this._nodeSize - overhead - sizeOfPointer) / (this.SizeOfRecord + sizeOfPointer);
      total = Int128.Min((count + 1) * total + count, ulong.MaxValue);
      sizesOfTotal[level] = _SizeOf((ulong)total);
    }

    return this._Walk(this._root, this._rootCount, this._depth, sizeOfCount, sizesOfTotal, []);
  }

  private static int _SizeOf(long limit) => _SizeOf((ulong)limit);

  private static int _SizeOf(ulong limit) => BitOperations.Log2(limit) / 8 + 1;

  private IEnumerable<Hdf5Message> _Walk(long address, long count, int level, int sizeOfCount, int[] sizesOfTotal, HashSet<long> seen) {
    if (!seen.Add(address))
      throw new InvalidDataException("An HDF5 B-tree contains itself.");

    var cursor = this._storage.At(address, this._nodeSize);
    var start = cursor.Position;
    if (level == 0)
      cursor.Expect("BTLF"u8);
    else
      cursor.Expect("BTIN"u8);

    cursor.Skip(2);
    var records = cursor.Position;
    cursor.Skip(count * this.SizeOfRecord);
    var children = new (long Address, long Count)[level == 0 ? 0 : count + 1];
    for (var i = 0; i < children.Length; ++i) {
      children[i] = (cursor.Address(this._storage.SizeOfOffsets), cursor.Length(sizeOfCount));
      cursor.Skip(level > 1 ? sizesOfTotal[level - 1] : 0);
    }

    cursor.Verify(start);
    for (var i = 0; i <= count; ++i) {
      if (level > 0)
        foreach (var record in this._Walk(children[i].Address, children[i].Count, level - 1, sizeOfCount, sizesOfTotal, seen))
          yield return record;

      if (i < count)
        yield return new(this.Type, 0, this._storage.Data, records + i * this.SizeOfRecord, this.SizeOfRecord);
    }
  }
}
