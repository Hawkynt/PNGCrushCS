using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.MetaRaster;

/// <summary>The tiles of a raster as they are stored, in memory or in a file too large for it, and where each of them is.</summary>
internal sealed class MetaRasterStore {

  internal const int EntrySize = 16;

  /// <summary>Data files up to this size are read at once.</summary>
  private const int _LARGEST_IN_MEMORY = 1 << 28;

  private readonly byte[]? _data;
  private readonly string? _path;
  private readonly long _length;
  private readonly byte[]? _index;

  public MetaRasterStore(byte[] data, byte[]? index) => (this._data, this._length, this._index) = (data, data.Length, index);

  public MetaRasterStore(FileInfo data, byte[]? index) {
    this._index = index;
    this._length = data.Length;
    if (data.Length <= _LARGEST_IN_MEMORY)
      this._data = File.ReadAllBytes(data.FullName);
    else
      this._path = data.FullName;
  }

  /// <summary>How many bytes of an index there are, or <c>null</c> where the raster has none.</summary>
  public long? IndexLength => this._index?.Length;

  /// <summary>Where a tile is and how large; a size of 0 is an empty one.</summary>
  public (long Place, long Size) Find(MetaRasterHeader header, long entry) {
    if (this._index is { } index) {
      var at = index.AsSpan((int)(entry * EntrySize));
      return (BinaryPrimitives.ReadInt64BigEndian(at), BinaryPrimitives.ReadInt64BigEndian(at[8..]));
    }

    return header.Compression == MetaRasterCompression.None && !header.IsDeflated && !header.IsZstd
      ? (entry * header.PageBytes, header.PageBytes)
      : (0, Math.Max(0, this._length - header.DataOffset));
  }

  /// <summary>Reads a tile as it is stored, or returns <c>null</c> for an empty one.</summary>
  /// <exception cref="InvalidDataException">The index points beyond the data, or the tile was never fetched.</exception>
  public byte[]? Read(MetaRasterHeader header, long entry) {
    var (place, size) = this.Find(header, entry);
    if (size == 0)
      return header.CachedSource != null && place == 0
        ? throw new InvalidDataException($"The raster is a cache of {header.CachedSource}, and a tile was never fetched from there.")
        : null;

    // No packing makes a tile twice as large as its samples, except where there are hardly any.
    place += header.DataOffset;
    if (place < 0 || size < 0 || place > this._length || size > this._length - place || size > header.PageBytes * 2L + (1 << 16))
      throw new InvalidDataException($"The raster's index states a tile of {size} bytes at {place}, and the data has {this._length}.");

    if (this._data is { } data)
      return data.AsSpan((int)place, (int)size).ToArray();

    var result = new byte[size];
    using var file = File.OpenHandle(this._path!);
    for (var done = 0; done < result.Length;)
      done += RandomAccess.Read(file, result.AsSpan(done), place + done) is > 0 and var count ? count : throw new InvalidDataException("The raster's data file is cut off.");

    return result;
  }
}
