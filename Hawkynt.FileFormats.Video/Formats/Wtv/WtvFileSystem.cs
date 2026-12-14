using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Wtv;

internal sealed class WtvFileSystem {

  internal const int SectorSize = 4096;
  internal static readonly Guid Signature = new("2000d8b7-4937-11da-a64e-0007e95ead8d");
  internal static readonly Guid DirectoryEntry = new("9174b792-7059-4470-88df-063b82cc213d");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

  internal WtvFileSystem(ReadOnlyMemory<byte> data) {
    this._data = data;
    if (data.Length < SectorSize || new Guid(data.Span[..16]) != Signature)
      throw new InvalidDataException("Invalid WTV file header.");

    var rootLength = U32(data.Span[48..]);
    var rootSector = U32(data.Span[56..]);
    if (rootLength is 0 or > SectorSize || rootSector == 0)
      throw new InvalidDataException("Invalid WTV root directory.");

    var root = this._Sector(rootSector)[..(int)rootLength];
    while (!root.IsEmpty) {
      if (root.Length < 48 || new Guid(root[..16]) != DirectoryEntry)
        throw new InvalidDataException("Invalid WTV directory entry.");
      var entryLength = U16(root[16..]);
      var flags = U64(root[24..]);
      var nameBytes = 2L * U32(root[32..]);
      if (entryLength > root.Length || nameBytes > entryLength - 40 || entryLength < 40)
        throw new InvalidDataException("Invalid WTV directory entry length.");

      var name = Encoding.Unicode.GetString(root.Slice(40, (int)nameBytes)).TrimEnd('\0');
      var length = flags & 0x0000FFFFFFFFFFFFUL;
      var tail = 40 + (int)nameBytes;
      // Bit 62 marks data stored directly in the directory rather than sector pointers.
      if ((flags & (1UL << 62)) != 0) {
        if (length > (ulong)(entryLength - tail))
          throw new InvalidDataException("Truncated inline WTV directory entry.");
      } else {
        if (entryLength - tail < 8)
          throw new InvalidDataException("Truncated WTV allocation descriptor.");
        if (!this._entries.TryAdd(name, new(flags, U32(root[tail..]), U32(root[(tail + 4)..]))))
          throw new InvalidDataException($"Duplicate WTV directory entry '{name}'.");
      }

      root = root[entryLength..];
    }
  }

  internal LogicalFile? Open(string name) {
    if (!this._entries.TryGetValue(name, out var entry))
      return null;

    var size = (entry.Flags & (1UL << 63)) != 0 ? SectorSize : 262144;
    var length = entry.Flags & 0x0000FFFFFFFFFFFFUL;
    if (length > (ulong)this._data.Length)
      throw new InvalidDataException($"WTV virtual file '{name}' exceeds the physical file.");
    if (entry.Depth > 2)
      throw new NotSupportedException($"WTV allocation depth {entry.Depth} is unsupported.");

    var count = (int)((length + (uint)size - 1) / (uint)size);
    if (count == 0)
      return new(this._data, [], size, 0);
    if (entry.Depth == 0 && count != 1 || entry.Depth == 1 && count > 1024 || count > 1024 * 1024)
      throw new InvalidDataException("WTV allocation depth cannot represent its virtual file length.");

    var sectors = new List<uint>(count);
    var tables = new HashSet<uint>();
    if (entry.Depth == 0)
      sectors.Add(entry.First);
    else if (entry.Depth == 1)
      this._ReadTable(entry.First, sectors, tables, count);
    else {
      tables.Add(entry.First);
      var outer = this._Sector(entry.First);
      for (var i = 0; i < SectorSize && sectors.Count < count; i += 4) {
        var pointer = U32(outer[i..]);
        if (pointer != 0)
          this._ReadTable(pointer, sectors, tables, count);
      }
    }

    if (sectors.Count != count)
      throw new InvalidDataException("WTV allocation table is too short.");

    var occupied = new HashSet<uint>(tables);
    for (var i = 0; i < sectors.Count; ++i) {
      var sector = sectors[i];
      var bytes = Math.Min((long)size, (long)length - (long)i * size);
      if (sector == 0 || (long)sector * SectorSize + bytes > this._data.Length)
        throw new InvalidDataException("WTV data extent is outside the physical file.");
      for (var part = 0; part < (bytes + SectorSize - 1) / SectorSize; ++part)
        if (!occupied.Add(sector + (uint)part))
          throw new InvalidDataException("Overlapping WTV allocation extents.");
    }

    return new(this._data, sectors.ToArray(), size, (int)length);
  }

  private void _ReadTable(uint sector, List<uint> sectors, HashSet<uint> tables, int count) {
    if (!tables.Add(sector))
      throw new InvalidDataException("Repeated WTV allocation table.");
    var table = this._Sector(sector);
    for (var i = 0; i < SectorSize && sectors.Count < count; i += 4) {
      var pointer = U32(table[i..]);
      if (pointer != 0)
        sectors.Add(pointer);
    }
  }

  private ReadOnlySpan<byte> _Sector(uint sector) {
    var offset = (long)sector * SectorSize;
    if (sector == 0 || offset > this._data.Length - SectorSize)
      throw new InvalidDataException("WTV sector pointer is outside the physical file.");
    return this._data.Span.Slice((int)offset, SectorSize);
  }

  internal static ushort U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
  internal static uint U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
  internal static ulong U64(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt64LittleEndian(data);
  internal static long I64(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt64LittleEndian(data);

  private readonly record struct Entry(ulong Flags, uint First, uint Depth);

  internal sealed class LogicalFile(ReadOnlyMemory<byte> data, uint[] sectors, int sectorSize, int length) {

    internal int Length { get; } = length;

    internal ReadOnlyMemory<byte> Read(int offset, int count) {
      if (offset < 0 || count < 0 || offset > this.Length - count)
        throw new InvalidDataException("WTV logical range is outside its virtual file.");
      if (count == 0)
        return ReadOnlyMemory<byte>.Empty;

      var first = offset / sectorSize;
      var within = offset % sectorSize;
      var last = (offset + count - 1) / sectorSize;
      var contiguous = true;
      for (var i = first + 1; i <= last; ++i)
        if (sectors[i] != sectors[i - 1] + sectorSize / SectorSize) {
          contiguous = false;
          break;
        }

      if (contiguous)
        return data.Slice(checked((int)((long)sectors[first] * SectorSize + within)), count);

      var result = new byte[count];
      for (var written = 0; written < count;) {
        var take = Math.Min(count - written, sectorSize - within);
        data.Span.Slice(checked((int)((long)sectors[first++] * SectorSize + within)), take).CopyTo(result.AsSpan(written));
        written += take;
        within = 0;
      }

      return result;
    }
  }
}
