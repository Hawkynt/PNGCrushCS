using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.EsriCompactCache;

/// <summary>A tile inside a bundle, by its place in it.</summary>
internal readonly record struct BundleEntry(int Column, int Row, long Offset, int Length);

/// <summary>A file with up to 128 by 128 tiles.</summary>
internal static class CompactCacheBundle {

  /// <summary>The tiles along each side of a bundle.</summary>
  public const int Side = 128;

  private const int _COUNT = Side * Side;
  private const int _HEADER = 64;
  private const int _OFFSET_SIZE = 5;
  private const int _INDEX_HEADER = 16;
  private const int _INDEX_TRAILER = 16;
  private const int _USER_HEADER_V1 = 16;
  private const int _USER_HEADER_V2 = 20 + _COUNT * sizeof(ulong);
  private const int _SIZE = sizeof(uint);

  /// <summary>Header and index of version 2, all that is read to know where the tiles are.</summary>
  public const int IndexedLength = _HEADER + _COUNT * sizeof(ulong);

  /// <summary>The size of a <c>.bundlx</c>.</summary>
  public const int IndexFileLength = _INDEX_HEADER + _COUNT * _OFFSET_SIZE + _INDEX_TRAILER;

  private static uint _At(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  /// <summary>The storage version of a bundle, or 0 where it is none.</summary>
  public static int VersionOf(ReadOnlySpan<byte> header)
    => header.Length < _HEADER || _At(header, 0) != 3 || _At(header, 12) != _OFFSET_SIZE || _At(header, 32) != 40 || _At(header, 36) != 0 ? 0
      : _At(header, 40) == _USER_HEADER_V1 && _At(header, 4) == _COUNT ? 1
      : _At(header, 60) == _COUNT * sizeof(ulong) ? 2
      : 0;

  /// <summary>Whether bytes are the start of a <c>.bundlx</c>.</summary>
  public static bool IsIndexFile(ReadOnlySpan<byte> header)
    => header.Length >= _INDEX_HEADER && _At(header, 0) == 3 && _At(header, 4) == 16 && _At(header, 8) == _COUNT && _At(header, 12) == _OFFSET_SIZE;

  /// <summary>Finds the tiles of a bundle of version 2.</summary>
  public static IEnumerable<BundleEntry> ReadIndex(byte[] start) {
    if (start.Length < IndexedLength)
      throw new InvalidDataException("A bundle ends before its index does.");

    for (var i = 0; i < _COUNT; ++i) {
      var entry = BinaryPrimitives.ReadUInt64LittleEndian(start.AsSpan(_HEADER + i * sizeof(ulong)));
      if (entry >> 40 is > 0 and var length)
        yield return new(i % Side, i / Side, (long)(entry & 0xFF_FFFF_FFFF), (int)length);
    }
  }

  /// <summary>Finds the tiles of a bundle of version 1, whose sizes stand before them.</summary>
  /// <param name="index">The file beside the bundle.</param>
  /// <param name="readSizes">Reads the numbers of four bytes at so many offsets of the bundle.</param>
  public static IEnumerable<BundleEntry> ReadIndex(byte[] index, Func<long[], uint[]> readSizes) {
    if (index.Length < IndexFileLength - _INDEX_TRAILER || !IsIndexFile(index))
      throw new InvalidDataException("The index of a bundle is damaged.");

    var offsets = new long[_COUNT];
    for (var i = 0; i < _COUNT; ++i) {
      var at = index.AsSpan(_INDEX_HEADER + i * _OFFSET_SIZE);
      offsets[i] = _At(at, 0) | (long)at[4] << 32;
    }

    var sizes = readSizes(offsets);
    for (var i = 0; i < _COUNT; ++i)
      if (sizes[i] > 0)
        yield return new(i / Side, i % Side, offsets[i] + _SIZE, (int)Math.Min(sizes[i], int.MaxValue));
  }

  /// <summary>Makes a bundle of version 2.</summary>
  public static byte[] Write(IReadOnlyList<(int Column, int Row, byte[] Data)> tiles) {
    var length = (long)IndexedLength;
    var largest = 0;
    foreach (var (_, _, data) in tiles) {
      length += _SIZE + data.Length;
      largest = Math.Max(largest, data.Length);
    }

    if (length > Array.MaxLength || largest >= 1 << 24)
      throw new ArgumentException("The tiles are larger than a bundle can hold.", nameof(tiles));

    var result = new byte[length];
    var header = result.AsSpan();
    ReadOnlySpan<uint> fields = [3, _COUNT, (uint)largest, _OFFSET_SIZE, 0, 0, (uint)length, 0, 40, 0, _USER_HEADER_V2, 3, 16, _COUNT, _OFFSET_SIZE, _COUNT * sizeof(ulong)];
    for (var i = 0; i < fields.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(header[(i * sizeof(uint))..], fields[i]);

    var at = IndexedLength;
    foreach (var (column, row, data) in tiles) {
      BinaryPrimitives.WriteInt32LittleEndian(header[at..], data.Length);
      at += _SIZE;
      data.CopyTo(header[at..]);
      BinaryPrimitives.WriteUInt64LittleEndian(header[(_HEADER + (row * Side + column) * sizeof(ulong))..], (ulong)data.Length << 40 | (uint)at);
      at += data.Length;
    }

    return result;
  }
}
