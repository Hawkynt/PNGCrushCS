using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace FileFormat.Hdf5;

/// <summary>Where the values of a dataset are in the file: in its header, in one piece, or in chunks that an index lists.</summary>
/// <remarks>Follows the specification, with the library's <c>H5Olayout.c</c>, <c>H5Dchunk.c</c>, <c>H5EA*.c</c> and <c>H5FA*.c</c> (BSD-3-Clause) for the indexes since version 1.10.</remarks>
internal sealed class Hdf5Layout {

  private enum _Kind { Compact, Contiguous, Chunked, Virtual }

  private enum _Index { Tree1, Single, Implicit, FixedArray, ExtensibleArray, Tree2 }

  /// <summary>A chunk: which one along each dimension, and where it is.</summary>
  private readonly record struct _Chunk(long[] Place, long Address, long Size, uint Mask);

  private const int _PARTIAL_CHUNKS_ARE_PLAIN = 1;
  private const int _SINGLE_CHUNK_IS_FILTERED = 2;

  private readonly Hdf5Storage _storage;
  private readonly _Kind _kind;
  private readonly _Index _index;
  private readonly int _flags;
  private readonly long _address;
  private readonly long _size;
  private readonly uint _mask;
  private readonly byte[] _compact = [];

  public Hdf5Layout(Hdf5Storage storage, Hdf5Cursor message, bool isElsewhere) {
    this._storage = storage;
    this.IsElsewhere = isElsewhere;
    var (offsets, lengths) = (storage.SizeOfOffsets, storage.SizeOfLengths);
    var version = message.Byte();
    if (version is 1 or 2) {
      var rank = message.Byte();
      this._kind = (_Kind)message.Byte();
      if (this._kind > _Kind.Chunked)
        throw new NotSupportedException($"HDF5 values are laid out in the unknown way {(int)this._kind}.");

      message.Skip(5);
      this._address = this._kind == _Kind.Compact ? -1 : message.Address(offsets);
      this._size = -1;
      var sizes = new long[rank];
      for (var i = 0; i < rank; ++i)
        sizes[i] = message.Int();
      if (this._kind == _Kind.Chunked)
        this.ChunkDimensions = _WithoutLast(sizes);
      else if (this._kind == _Kind.Compact)
        this._compact = message.Take(message.Int()).ToArray();

      return;
    }

    if (version is not (3 or 4 or 5))
      throw new NotSupportedException($"An HDF5 layout message has version {version}.");

    this._kind = (_Kind)message.Byte();
    switch (this._kind) {
      case _Kind.Compact:
        this._compact = message.Take(message.Short()).ToArray();
        break;
      case _Kind.Contiguous:
        this._address = message.Address(offsets);
        this._size = message.Length(lengths);
        break;
      case _Kind.Chunked when version == 3: {
        var sizes = new long[message.Byte()];
        this._address = message.Address(offsets);
        for (var i = 0; i < sizes.Length; ++i)
          sizes[i] = message.Int();

        this.ChunkDimensions = _WithoutLast(sizes);
        break;
      }
      case _Kind.Chunked: {
        this._flags = message.Byte();
        var sizes = new long[message.Byte()];
        var width = message.Byte();
        if (width is 0 or > 8)
          throw new InvalidDataException($"The sizes of an HDF5 chunk have {width} bytes.");

        for (var i = 0; i < sizes.Length; ++i)
          sizes[i] = message.Length(width);

        this.ChunkDimensions = _WithoutLast(sizes);
        this._index = (_Index)message.Byte();
        switch (this._index) {
          case _Index.Single when (this._flags & _SINGLE_CHUNK_IS_FILTERED) != 0:
            this._size = message.Length(lengths);
            this._mask = message.Int();
            break;
          case _Index.Single or _Index.Implicit:
            this._size = -1;
            break;
          case _Index.FixedArray:
            message.Skip(1);
            break;
          case _Index.ExtensibleArray:
            message.Skip(5);
            break;
          case _Index.Tree2:
            message.Skip(6);
            break;
          default:
            throw new NotSupportedException($"HDF5 chunks are indexed in the unknown way {(int)this._index}.");
        }

        this._address = message.Address(offsets);
        break;
      }
      case _Kind.Virtual:
        break;
      default:
        throw new NotSupportedException($"HDF5 values are laid out in the unknown way {(int)this._kind}.");
    }
  }

  /// <summary>The file the header is in.</summary>
  public Hdf5Storage Storage => this._storage;

  /// <summary>Whether there are no values here, but in files of their own or in other datasets.</summary>
  public bool HasNoValues => this.IsElsewhere || this._kind == _Kind.Virtual;

  /// <summary>Whether the values are in files of their own.</summary>
  public bool IsElsewhere { get; }

  public long[]? ChunkDimensions { get; }

  /// <summary>The last size of a chunk is that of a value.</summary>
  private static long[] _WithoutLast(long[] sizes)
    => sizes.Length > 1 && Array.TrueForAll(sizes, static s => s > 0) ? sizes[..^1] : throw new InvalidDataException("An HDF5 dataset has chunks without a size.");

  /// <summary>Reads all values.</summary>
  /// <param name="dataset">The dataset this belongs to.</param>
  /// <param name="size">How many bytes the values have.</param>
  /// <param name="check">Is told before room is made for how many bytes, and how many the file has for them.</param>
  public byte[] Read(Hdf5Dataset dataset, int size, Action<Int128, long> check) {
    if (this._kind == _Kind.Virtual)
      throw new NotSupportedException($"The dataset {dataset.Path} is virtual: it is put together from others, which is not read.");
    if (this.IsElsewhere)
      throw new NotSupportedException($"The values of the dataset {dataset.Path} are in files of their own, which are not read.");

    switch (this._kind) {
      case _Kind.Compact:
        return this._compact.Length >= size ? this._compact[..size] : throw new InvalidDataException($"The dataset {dataset.Path} has {this._compact.Length} bytes instead of {size}.");
      case _Kind.Contiguous when this._address >= 0:
        if (this._size >= 0 && this._size < size)
          throw new InvalidDataException($"The dataset {dataset.Path} has {this._size} bytes instead of {size}.");

        return this._storage.At(this._address, size).Take(size).ToArray();
      case _Kind.Contiguous:
        check(size, 0);
        return _Filled(dataset, size);
      default:
        return this._ReadChunks(dataset, size, check);
    }
  }

  private static byte[] _Filled(Hdf5Dataset dataset, int size) {
    var result = new byte[size];
    if (dataset.FillValue is not { } fill || !fill.AsSpan().ContainsAnyExcept((byte)0))
      return result;
    if (fill.Length != dataset.Type.Size)
      throw new InvalidDataException($"The fill value of the dataset {dataset.Path} has {fill.Length} bytes instead of {dataset.Type.Size}.");

    fill.CopyTo(result, 0);
    for (var done = fill.Length; done < size; done *= 2)
      result.AsSpan(0, Math.Min(done, size - done)).CopyTo(result.AsSpan(done));

    return result;
  }

  private byte[] _ReadChunks(Hdf5Dataset dataset, int size, Action<Int128, long> check) {
    var dimensions = dataset.Dimensions!.ToArray();
    var chunk = this.ChunkDimensions!;
    if (chunk.Length != dimensions.Length)
      throw new InvalidDataException($"The dataset {dataset.Path} has {dimensions.Length} dimensions and chunks of {chunk.Length}.");

    var sizeOfValue = dataset.Type.Size;
    var whole = chunk.Aggregate((Int128)sizeOfValue, static (product, length) => Int128.Min(product * length, long.MaxValue));
    var filters = dataset.Filters.ToArray();

    // Only chunks that hold something of the dataset as it is now; it may have been larger once.
    var chunks = (this._address < 0 ? [] : this._Chunks(dataset, dimensions, (long)whole))
      .Where(c => c.Address >= 0 && !c.Place.Where((p, i) => p >= (dimensions[i] + chunk[i] - 1) / chunk[i]).Any()).ToArray();
    var stored = 0L;
    foreach (var (_, _, length, _) in chunks)
      stored = checked(stored + length);

    // Chunks do not share their bytes, so together they are not larger than the file.
    if (stored > this._storage.Data.Length)
      throw new InvalidDataException($"The chunks of the dataset {dataset.Path} have {stored} bytes in a file of {this._storage.Data.Length}.");

    check(size, stored);
    var result = _Filled(dataset, size);
    if (chunks.Length == 0)
      return result;
    if (whole > Array.MaxLength)
      throw new NotSupportedException($"The dataset {dataset.Path} has chunks of {whole} bytes.");

    check(whole, stored);
    foreach (var (place, address, length, mask) in chunks) {
      var isPlain = filters.Length == 0
        || (this._flags & _PARTIAL_CHUNKS_ARE_PLAIN) != 0 && place.Where((p, i) => (p + 1) * chunk[i] > dimensions[i]).Any();
      var bytes = this._storage.At(address, length).Take(length);
      if (isPlain && length < whole)
        throw new InvalidDataException($"A chunk of the dataset {dataset.Path} has {length} bytes instead of {whole}.");

      _Place(isPlain ? bytes : Hdf5Filter.Undo(filters, mask, bytes.ToArray(), (long)whole), result, place, chunk, dimensions, sizeOfValue);
    }

    return result;
  }

  /// <summary>Copies the part of a chunk that lies inside the dataset, row by row.</summary>
  private static void _Place(ReadOnlySpan<byte> bytes, byte[] target, long[] place, long[] chunk, long[] dimensions, int sizeOfValue) {
    var rank = chunk.Length;
    var (steps, chunkSteps) = (_Steps(dimensions), _Steps(chunk));
    var counts = new long[rank];
    var to = 0L;
    for (var i = 0; i < rank; ++i) {
      counts[i] = Math.Min(chunk[i], dimensions[i] - place[i] * chunk[i]);
      to += place[i] * chunk[i] * steps[i];
    }

    var row = (int)counts[^1] * sizeOfValue;
    var index = new long[rank];
    var from = 0L;
    for (;;) {
      bytes.Slice((int)(from * sizeOfValue), row).CopyTo(target.AsSpan((int)(to * sizeOfValue)));
      var axis = rank - 2;
      for (; axis >= 0; --axis) {
        from += chunkSteps[axis];
        to += steps[axis];
        if (++index[axis] < counts[axis])
          break;

        from -= counts[axis] * chunkSteps[axis];
        to -= counts[axis] * steps[axis];
        index[axis] = 0;
      }

      if (axis < 0)
        return;
    }
  }

  private static long[] _Steps(long[] lengths) {
    var result = new long[lengths.Length];
    var step = 1L;
    for (var i = lengths.Length - 1; i >= 0; --i) {
      result[i] = step;
      step = (long)Int128.Min((Int128)step * lengths[i], long.MaxValue);
    }

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // The indexes
  // ------------------------------------------------------------------------------------------

  private IEnumerable<_Chunk> _Chunks(Hdf5Dataset dataset, long[] dimensions, long whole) {
    var chunk = this.ChunkDimensions!;
    var rank = chunk.Length;
    var (offsets, lengths) = (this._storage.SizeOfOffsets, this._storage.SizeOfLengths);
    switch (this._index) {
      case _Index.Tree1:
        foreach (var (key, address) in this._storage.WalkTree(this._address, 1, 8 + 8 * (rank + 1))) {
          var (size, mask) = (key.Int(), key.Int());
          yield return new([.. Enumerable.Range(0, rank).Select(i => key.Length(8) / chunk[i])], address, size, mask);
        }

        break;
      case _Index.Single:
        yield return new(new long[rank], this._address, this._size >= 0 ? this._size : whole, this._mask);
        break;
      case _Index.Tree2: {
        var tree = new Hdf5Tree(this._storage, this._address);
        var sizeOfSize = tree.SizeOfRecord - offsets - 4 - 8 * rank;
        foreach (var record in tree.Records()) {
          var body = record.Open();
          var address = body.Address(offsets);
          var (size, mask) = tree.Type == 11 && sizeOfSize is > 0 and <= 8 ? (body.Length(sizeOfSize), body.Int()) : (whole, 0);
          yield return new([.. Enumerable.Range(0, rank).Select(_ => body.Length(8))], address, size, mask);
        }

        break;
      }
      default: {
        // These number the chunks through, by how many there can be. The dimension without end comes first.
        var maximum = dataset.MaximumDimensions?.ToArray() ?? dimensions;
        var endless = Array.LastIndexOf(maximum, -1);
        var order = Enumerable.Range(0, rank).Where(i => i != endless || this._index != _Index.ExtensibleArray).ToList();
        if (order.Count < rank)
          order.Insert(0, endless);

        var steps = _Steps([.. order.Select(i => maximum[i] < 0 ? 1 : (maximum[i] + chunk[i] - 1) / chunk[i])]);
        var entries = this._index switch {
          _Index.FixedArray => this._FixedArray(),
          _Index.ExtensibleArray => this._ExtensibleArray(),
          _ => this._Implicit(maximum, chunk, whole),
        };
        foreach (var (number, address, size, mask) in entries) {
          var place = new long[rank];
          var rest = number;
          for (var i = 0; i < rank; ++i)
            (place[order[i]], rest) = Math.DivRem(rest, steps[i]);

          yield return new(place, address, size < 0 ? whole : size, mask);
        }

        break;
      }
    }
  }

  /// <summary>All chunks one after the other.</summary>
  private IEnumerable<(long Number, long Address, long Size, uint Mask)> _Implicit(long[] maximum, long[] chunk, long whole) {
    var count = maximum.Select((m, i) => (m + chunk[i] - 1) / chunk[i]).Aggregate((Int128)1, static (product, length) => Int128.Min(product * length, long.MaxValue));
    if (count * whole > this._storage.Data.Length)
      throw new InvalidDataException($"An HDF5 dataset has {count} chunks of {whole} bytes in a file of {this._storage.Data.Length}.");

    for (var i = 0L; i < count; ++i)
      yield return (i, this._address + i * whole, -1, 0);
  }

  /// <summary>Reads an entry of an array: an address, and for chunks that went through filters a size and which filters were left out.</summary>
  private (long Address, long Size, uint Mask) _Entry(Hdf5Cursor cursor, bool isFiltered, int sizeOfEntry) {
    var address = cursor.Address(this._storage.SizeOfOffsets);
    return isFiltered ? (address, cursor.Length(sizeOfEntry - this._storage.SizeOfOffsets - 4), cursor.Int()) : (address, -1, 0);
  }

  private void _CheckEntry(bool isFiltered, int size) {
    if (size - this._storage.SizeOfOffsets is var more && (isFiltered ? more is < 5 or > 12 : more != 0))
      throw new InvalidDataException($"The index of HDF5 chunks has entries of {size} bytes.");
  }

  private IEnumerable<(long Number, long Address, long Size, uint Mask)> _FixedArray() {
    var header = this._storage.At(this._address);
    var start = header.Position;
    header.Expect("FAHD"u8);
    header.Skip(1);
    var isFiltered = header.Byte() == 1;
    var sizeOfEntry = header.Byte();
    var pageBits = header.Byte();
    var count = header.Length(this._storage.SizeOfLengths);
    var address = header.Address(this._storage.SizeOfOffsets);
    header.Verify(start);
    this._CheckEntry(isFiltered, sizeOfEntry);
    if (address < 0)
      yield break;

    var block = this._storage.At(address);
    start = block.Position;
    block.Expect("FADB"u8);
    block.Skip(2 + this._storage.SizeOfOffsets);
    var page = pageBits < 62 ? 1L << pageBits : long.MaxValue;
    if (count <= page) {
      for (var i = 0L; i < count; ++i) {
        var (chunk, size, mask) = this._Entry(block, isFiltered, sizeOfEntry);
        yield return (i, chunk, size, mask);
      }

      block.Verify(start);
      yield break;
    }

    // Many entries are in pages, and a bit for each says whether it was ever written.
    var pages = (count - 1) / page + 1;
    var written = block.Take((pages + 7) / 8).ToArray();
    block.Verify(start);
    for (var p = 0L; p < pages; ++p) {
      var entries = Math.Min(page, count - p * page);
      if ((written[p / 8] >> 7 - (int)(p % 8) & 1) == 0) {
        block.Skip(entries * sizeOfEntry + 4);
        continue;
      }

      start = block.Position;
      for (var i = 0L; i < entries; ++i) {
        var (chunk, size, mask) = this._Entry(block, isFiltered, sizeOfEntry);
        yield return (p * page + i, chunk, size, mask);
      }

      block.Verify(start);
    }
  }

  private IEnumerable<(long Number, long Address, long Size, uint Mask)> _ExtensibleArray() {
    var (offsets, lengths) = (this._storage.SizeOfOffsets, this._storage.SizeOfLengths);
    var header = this._storage.At(this._address);
    var start = header.Position;
    header.Expect("EAHD"u8);
    header.Skip(1);
    var isFiltered = header.Byte() == 1;
    var sizeOfEntry = header.Byte();
    var bits = header.Byte();
    var countInIndex = header.Byte();
    var leastInBlock = header.Byte();
    var leastPointers = header.Byte();
    var pageBits = header.Byte();
    header.Skip(4 * lengths);
    var count = header.Length(lengths);
    header.Skip(lengths);
    var address = header.Address(offsets);
    header.Verify(start);
    this._CheckEntry(isFiltered, sizeOfEntry);
    if (!BitOperations.IsPow2(leastInBlock) || !BitOperations.IsPow2(leastPointers) || bits > 64 || pageBits > 31 || bits < BitOperations.Log2(leastInBlock))
      throw new InvalidDataException("The index of HDF5 chunks has an impossible shape.");
    if (address < 0)
      yield break;

    var index = this._storage.At(address);
    start = index.Position;
    index.Expect("EAIB"u8);
    index.Skip(2 + offsets);
    var number = 0L;
    for (; number < countInIndex; ++number) {
      var (chunk, size, mask) = this._Entry(index, isFiltered, sizeOfEntry);
      if (number < count)
        yield return (number, chunk, size, mask);
    }

    // Super blocks hold ever more data blocks, which hold ever more entries. Those of the first ones are listed here directly.
    var superBlocks = 1 + bits - BitOperations.Log2(leastInBlock);
    var direct = 2 * BitOperations.Log2(leastPointers);
    var blocks = new long[2 * (leastPointers - 1)];
    for (var i = 0; i < blocks.Length; ++i)
      blocks[i] = index.Address(offsets);

    var supers = new long[Math.Max(0, superBlocks - direct)];
    for (var i = 0; i < supers.Length; ++i)
      supers[i] = index.Address(offsets);

    index.Verify(start);
    var page = 1L << pageBits;
    var sizeOfNumber = (bits + 7) / 8;
    for (int s = 0, next = 0; s < superBlocks && number < count; ++s) {
      var blockCount = 1L << s / 2;
      var entries = (1L << (s + 1) / 2) * leastInBlock;
      var pages = entries > page ? entries / page : 0;
      byte[] written = [];
      Hdf5Cursor? super = null;
      if (s >= direct) {
        if (supers[s - direct] < 0) {
          number += blockCount * entries;
          continue;
        }

        super = this._storage.At(supers[s - direct]);
        super.Expect("EASB"u8);
        super.Skip(2 + offsets + sizeOfNumber);
        if (pages > 0)
          written = super.Take(blockCount * ((pages + 7) / 8)).ToArray();
      }

      for (var b = 0L; b < blockCount && number < count; ++b) {
        var place = super?.Address(offsets) ?? blocks[next++];
        if (place < 0) {
          number += entries;
          continue;
        }

        var block = this._storage.At(place);
        start = block.Position;
        block.Expect("EADB"u8);
        block.Skip(2 + offsets + sizeOfNumber);
        if (pages > 0)
          block.Verify(start);

        for (var p = 0L; p < Math.Max(1, pages); ++p) {
          var length = pages > 0 ? page : entries;

          // The bits run through all the blocks, though each has whole bytes set aside.
          var bit = b * pages + p;
          if (pages > 0 && written.Length > 0 && (written[bit / 8] >> 7 - (int)(bit % 8) & 1) == 0) {
            block.Skip(length * sizeOfEntry + 4);
            number += length;
            continue;
          }

          if (pages > 0)
            start = block.Position;

          for (var i = 0L; i < length; ++i, ++number) {
            var (chunk, size, mask) = this._Entry(block, isFiltered, sizeOfEntry);
            if (number < count)
              yield return (number, chunk, size, mask);
          }

          block.Verify(start);
        }
      }
    }
  }
}
