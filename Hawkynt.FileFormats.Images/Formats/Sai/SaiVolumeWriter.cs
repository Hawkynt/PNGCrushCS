using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileFormat.Sai;

/// <summary>Lays files out as the file system of a SAI document, in the order the application does.</summary>
internal static class SaiVolumeWriter {

  private const uint _TableStep = SaiVolume.BlocksPerTable;

  /// <summary>Writes files and folders; a path ending in a slash is a folder, and what is in it follows it.</summary>
  /// <param name="files">The paths and what is in them.</param>
  /// <param name="time">When all of it was written, in steps of 100 ns since 1601.</param>
  /// <param name="salt">Two numbers without a meaning that the header begins with.</param>
  public static byte[] Write(IReadOnlyList<(string Path, byte[] Data)> files, ulong time, ulong salt) {
    var entries = new List<(string Folder, string Name, bool IsFolder, byte[] Data)>();
    foreach (var (path, data) in files) {
      var isFolder = path.EndsWith('/');
      var name = isFolder ? path[..^1] : path;
      var slash = name.LastIndexOf('/') + 1;
      entries.Add((name[..slash], name[slash..], isFolder, data));
    }

    // The root comes first, then every file and folder where it stands in the list.
    var next = SaiVolume.FirstBlock;
    var root = _FolderSize(entries, "/");
    var rootBlock = _Allocate(ref next, root);
    var blocks = new uint[entries.Count];
    var sizes = new int[entries.Count];
    for (var i = 0; i < entries.Count; ++i) {
      var entry = entries[i];
      sizes[i] = entry.IsFolder ? _FolderSize(entries, $"{entry.Folder}{entry.Name}/") : entry.Data.Length;
      blocks[i] = _Allocate(ref next, sizes[i]);
    }

    var count = next;
    var result = new byte[checked((int)count * SaiVolume.BlockSize)];
    var chain = new Dictionary<uint, uint>();
    Put(rootBlock, FolderOf("/"));
    for (var i = 0; i < entries.Count; ++i)
      Put(blocks[i], entries[i].IsFolder ? FolderOf($"{entries[i].Folder}{entries[i].Name}/") : entries[i].Data);

    var tables = (count + _TableStep - 1) / _TableStep;
    var header = result.AsSpan(SaiVolume.BlockSize, SaiVolume.BlockSize);
    BinaryPrimitives.WriteUInt64LittleEndian(header, salt);
    "VFS-0001"u8.CopyTo(header[8..]);
    BinaryPrimitives.WriteUInt32LittleEndian(header[16..], _IsTable(next) ? next + 1 : next);
    BinaryPrimitives.WriteUInt32LittleEndian(header[20..], tables * _TableStep);
    BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)chain.Count);
    _PutEntry(header[SaiVolume.RootOffset..], 0, "", 0, rootBlock, root, time);
    chain[1] = SaiVolume.FirstBlock;

    for (var number = 0u; number < count; number += _TableStep)
      _Seal(result, number, count, chain);
    return result;

    void Put(uint block, ReadOnlySpan<byte> data) {
      while (data.Length > 0) {
        var part = data[..Math.Min(data.Length, SaiVolume.BlockSize)];
        part.CopyTo(result.AsSpan((int)block * SaiVolume.BlockSize));
        data = data[part.Length..];
        var following = _IsTable(block + 1) ? block + 2 : block + 1;
        chain[block] = data.Length > 0 ? following : 0;
        block = following;
      }
    }

    byte[] FolderOf(string folder) {
      var bytes = new byte[_FolderSize(entries, folder)];
      var at = 0;
      for (var i = 0; i < entries.Count; ++i)
        if (entries[i].Folder == folder) {
          _PutEntry(bytes.AsSpan(at), SaiVolume.UsedFlag, entries[i].Name, entries[i].IsFolder ? SaiVolume.FolderType : SaiVolume.FileType, blocks[i], sizes[i], time);
          at += SaiVolume.EntrySize;
        }
      return bytes;
    }
  }

  private static int _FolderSize(List<(string Folder, string Name, bool IsFolder, byte[] Data)> entries, string folder) {
    var count = 0;
    foreach (var entry in entries)
      if (entry.Folder == folder)
        ++count;
    return count * SaiVolume.EntrySize;
  }

  private static bool _IsTable(uint block) => block % _TableStep == 0;

  /// <summary>Takes the next blocks for that many bytes and tells the first of them; an empty file has none.</summary>
  private static uint _Allocate(ref uint next, int size) {
    if (size == 0)
      return 0;
    if (_IsTable(next))
      ++next;

    var first = next;
    for (var left = (size + SaiVolume.BlockSize - 1) / SaiVolume.BlockSize; left > 0; ++next)
      if (!_IsTable(next))
        --left;
    return first;
  }

  private static void _PutEntry(Span<byte> target, uint flags, string name, byte type, uint block, int size, ulong time) {
    BinaryPrimitives.WriteUInt32LittleEndian(target, flags);
    Encoding.ASCII.GetBytes(name, target.Slice(4, SaiVolume.NameSize));
    target[0x26] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(target[0x28..], block);
    BinaryPrimitives.WriteInt32LittleEndian(target[0x2C..], size);
    BinaryPrimitives.WriteUInt64LittleEndian(target[0x30..], time);
  }

  /// <summary>Encrypts the blocks of one table and writes the table. Free entries name the block after them.</summary>
  private static void _Seal(byte[] volume, uint number, uint count, Dictionary<uint, uint> chain) {
    var table = new uint[SaiVolume.WordsPerBlock];
    for (var i = 0u; i < _TableStep; ++i) {
      var block = number + i;
      table[i * 2 + 1] = _IsTable(block + 1) ? block + 2 : block + 1;
      if (i == 0 || block >= count || !chain.TryGetValue(block, out var next))
        continue;

      var words = MemoryMarshal.Cast<byte, uint>(volume.AsSpan((int)block * SaiVolume.BlockSize, SaiVolume.BlockSize));
      _SwapOnBigEndian(words);
      var checksum = SaiCipher.Checksum(words);
      SaiCipher.EncryptData(words, checksum);
      _SwapOnBigEndian(words);
      (table[i * 2], table[i * 2 + 1]) = (checksum, next);
    }

    table[1] = SaiVolume.TableMark;
    table[0] = SaiCipher.Checksum(table.AsSpan(1));
    SaiCipher.EncryptTable(table, number);
    _SwapOnBigEndian(table);
    MemoryMarshal.AsBytes(table.AsSpan()).CopyTo(volume.AsSpan((int)number * SaiVolume.BlockSize));
  }

  private static void _SwapOnBigEndian(Span<uint> words) {
    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(words, words);
  }
}
