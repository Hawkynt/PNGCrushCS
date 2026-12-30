using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileFormat.Sai;

/// <summary>The small file system a SAI document is: encrypted blocks, a table for every 512 of them, folders and files.</summary>
internal sealed class SaiVolume {

  public const int BlockSize = 4096;
  public const int WordsPerBlock = BlockSize / 4;
  public const int BlocksPerTable = 512;
  public const int EntrySize = 64;
  public const int NameSize = 32;
  public const int RootOffset = 0x40;
  public const uint UsedFlag = 0x80000000;
  public const byte FolderType = 0x10;
  public const byte FileType = 0x80;

  /// <summary>What the first entry of a table has as its next block.</summary>
  public const uint TableMark = 0x1000;

  /// <summary>The first block after the tables and the header, and what the header has as its next block.</summary>
  public const uint FirstBlock = 2;

  private const int _BlocksPerLegacyCipher = 4096;
  private const int _MaximumDepth = 8;

  private readonly byte[] _data;
  private readonly uint[]?[] _tables;
  private readonly bool _isLegacy;
  private readonly Dictionary<string, (uint Block, int Size)> _files = new(StringComparer.OrdinalIgnoreCase);
  private long _blocksLeft;

  public SaiVolume(byte[] data) {
    if (data.Length < 3 * BlockSize || !HasSignature(data))
      throw new InvalidDataException("This is not a PaintTool SAI document: its first block is no table of blocks.");

    this._data = data;
    this._blocksLeft = data.Length / BlockSize;
    this._tables = new uint[]?[(data.Length / BlockSize + BlocksPerTable - 1) / BlocksPerTable];

    var header = new byte[BlockSize];
    this._ReadBlock(1, header);
    this._isLegacy = header.AsSpan(8, 8).SequenceEqual("VFS-0000"u8);
    if (!this._isLegacy && !header.AsSpan(8, 8).SequenceEqual("VFS-0001"u8))
      throw new InvalidDataException("The header of the document names no known version of its file system.");

    this._List("", _BlockOf(header.AsSpan(RootOffset)), _SizeOf(header.AsSpan(RootOffset)), 0);
  }

  /// <summary>The paths of all files, in the order of their folders.</summary>
  public IReadOnlyCollection<string> Paths => this._files.Keys;

  /// <summary>Whether the first block of a file is the table a document begins with. 16 bytes tell, a whole block proves it.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 16)
      return false;

    var words = _WordsOf(header[..Math.Min(header.Length & ~3, BlockSize)]);
    SaiCipher.DecryptTable(words, 0);
    return words[1] == TableMark && words[3] == FirstBlock && (words[2] & 1) == 1 && (words.Length < WordsPerBlock ? (words[0] & 1) == 1 : words[0] == SaiCipher.Checksum(words.AsSpan(1)));
  }

  /// <summary>The bytes of a file, or null where there is none of that path.</summary>
  public byte[]? Read(string path) => this._files.TryGetValue(path, out var file) ? this._ReadChain(file.Block, file.Size) : null;

  private void _List(string folder, uint block, int size, int depth) {
    if (depth > _MaximumDepth)
      throw new InvalidDataException("The folders of the document are nested too deeply.");

    this._Take(size);
    var entries = this._ReadChain(block, size).AsSpan();
    for (; entries.Length >= EntrySize; entries = entries[EntrySize..]) {
      if (BinaryPrimitives.ReadUInt32LittleEndian(entries) == 0)
        continue;

      var name = entries.Slice(4, NameSize);
      var end = name.IndexOf((byte)0);
      var path = folder + "/" + Encoding.Latin1.GetString(end < 0 ? name : name[..end]);
      var (first, length) = (_BlockOf(entries), _SizeOf(entries));
      switch (entries[0x26]) {
        case FolderType:
          this._List(path, first, length, depth + 1);
          break;
        case FileType:
          this._Take(length);
          if (!this._files.TryAdd(path, (first, length)))
            throw new InvalidDataException($"The document has two files named {path}.");
          break;
        default:
          throw new InvalidDataException($"{path} is neither a file nor a folder.");
      }
    }
  }

  /// <summary>Counts blocks that belong to a file. No two share any, so there are never more than the document has.</summary>
  private void _Take(int size) {
    this._blocksLeft -= (size + BlockSize - 1L) / BlockSize;
    if (this._blocksLeft < 0)
      throw new InvalidDataException("The files in the document are larger than the document.");
  }

  private byte[] _ReadChain(uint block, int size) {
    var result = new byte[size];
    var buffer = new byte[BlockSize];
    for (var at = 0; at < size; at += BlockSize) {
      this._ReadBlock(block, buffer);
      buffer.AsSpan(0, Math.Min(BlockSize, size - at)).CopyTo(result.AsSpan(at));
      block = this._TableOf(block)[block % BlocksPerTable * 2 + 1];
    }

    return result;
  }

  private void _ReadBlock(uint block, Span<byte> target) {
    if (block % BlocksPerTable == 0 || block >= this._data.Length / BlockSize)
      throw new InvalidDataException($"The document has no data block {block}.");

    var checksum = this._TableOf(block)[block % BlocksPerTable * 2];
    var words = MemoryMarshal.Cast<byte, uint>(target);
    _CopyWords(this._data.AsSpan((int)block * BlockSize, BlockSize), words);
    SaiCipher.DecryptData(words, checksum);
    if (checksum == 0 || SaiCipher.Checksum(words) != checksum)
      throw new InvalidDataException($"The checksum of block {block} is wrong, the document is damaged.");

    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(words, words);
  }

  private uint[] _TableOf(uint block) {
    var index = block / BlocksPerTable;
    if (this._tables[index] is { } known)
      return known;

    var number = index * BlocksPerTable;
    var words = _WordsOf(this._data.AsSpan((int)number * BlockSize, BlockSize));
    if (!this._isLegacy || number % _BlocksPerLegacyCipher == 0)
      SaiCipher.DecryptTable(words, number);
    if (words[0] != SaiCipher.Checksum(words.AsSpan(1)))
      throw new InvalidDataException($"The checksum of the table in block {number} is wrong, the document is damaged.");

    return this._tables[index] = words;
  }

  private static uint _BlockOf(ReadOnlySpan<byte> entry) => BinaryPrimitives.ReadUInt32LittleEndian(entry[0x28..]);

  private static int _SizeOf(ReadOnlySpan<byte> entry) {
    var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[0x2C..]);
    return size <= int.MaxValue - BlockSize ? (int)size : throw new InvalidDataException("A file in the document is larger than the document.");
  }

  private static uint[] _WordsOf(ReadOnlySpan<byte> bytes) {
    var words = new uint[bytes.Length / 4];
    _CopyWords(bytes, words);
    return words;
  }

  private static void _CopyWords(ReadOnlySpan<byte> bytes, Span<uint> words) {
    MemoryMarshal.Cast<byte, uint>(bytes).CopyTo(words);
    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(words, words);
  }
}
