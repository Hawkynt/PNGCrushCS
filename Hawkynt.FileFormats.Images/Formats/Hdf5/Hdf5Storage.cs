using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>A piece of an object header.</summary>
/// <param name="Type">What it is about; the numbers are those of the format specification.</param>
/// <param name="Flags">Bit 1 says that only the place of the message is here.</param>
/// <param name="Buffer">The bytes it lies in.</param>
/// <param name="Start">Where it begins.</param>
/// <param name="Length">How long it is.</param>
internal readonly record struct Hdf5Message(int Type, byte Flags, byte[] Buffer, int Start, int Length) {

  public Hdf5Cursor Open() => new(this.Buffer, this.Start, this.Length);

  public byte[] ToArray() => this.Buffer.AsSpan(this.Start, this.Length).ToArray();
}

/// <summary>A whole HDF5 file in memory: finds structures by their address.</summary>
/// <remarks>Follows the <em>HDF5 File Format Specification Version 3.0</em>, and the HDF5 library (BSD-3-Clause) where it is silent.</remarks>
internal sealed class Hdf5Storage {

  public const int DataspaceMessage = 0x1;
  public const int LinkInfoMessage = 0x2;
  public const int DatatypeMessage = 0x3;
  public const int OldFillValueMessage = 0x4;
  public const int FillValueMessage = 0x5;
  public const int LinkMessage = 0x6;
  public const int ExternalFilesMessage = 0x7;
  public const int LayoutMessage = 0x8;
  public const int GroupInfoMessage = 0xA;
  public const int FilterMessage = 0xB;
  public const int AttributeMessage = 0xC;
  public const int CommentMessage = 0xD;
  public const int SharedTableMessage = 0xF;
  public const int ContinuationMessage = 0x10;
  public const int SymbolTableMessage = 0x11;
  public const int ModificationTimeMessage = 0x12;
  public const int DriverMessage = 0x14;
  public const int AttributeInfoMessage = 0x15;
  public const int ReferenceCountMessage = 0x16;

  /// <summary>What every HDF5 file starts with, or has at 512, 1024, 2048 and so on behind something else.</summary>
  public static ReadOnlySpan<byte> Signature => [0x89, (byte)'H', (byte)'D', (byte)'F', 0x0D, 0x0A, 0x1A, 0x0A];

  private readonly Dictionary<int, long> _sharedHeaps = [];
  private readonly Dictionary<long, Hdf5FractalHeap> _heaps = [];
  private readonly Dictionary<long, Dictionary<int, (int Start, int Length)>> _collections = [];

  public Hdf5Storage(byte[] data) {
    this.Data = data;
    this.Base = FindSignature(data) is >= 0 and var at ? at : throw new InvalidDataException("There is no HDF5 signature in the file.");
    var header = new Hdf5Cursor(data, this.Base, data.Length - this.Base);
    header.Skip(Signature.Length);
    this.Version = header.Byte();
    var extension = -1L;
    var driver = -1L;
    long end;
    switch (this.Version) {
      case 0 or 1:
        header.Skip(4);
        this._ReadSizes(header);
        header.Skip(1 + 2 + 2 + 4 + (this.Version == 1 ? 4 : 0));
        header.Address(this.SizeOfOffsets);
        header.Address(this.SizeOfOffsets);
        end = header.Address(this.SizeOfOffsets);
        driver = header.Address(this.SizeOfOffsets);
        header.Skip(this.SizeOfOffsets);
        this.Root = header.Address(this.SizeOfOffsets);
        break;
      case 2 or 3:
        this._ReadSizes(header);
        header.Skip(1);
        header.Address(this.SizeOfOffsets);
        extension = header.Address(this.SizeOfOffsets);
        end = header.Address(this.SizeOfOffsets);
        this.Root = header.Address(this.SizeOfOffsets);
        header.Verify(this.Base);
        break;
      default:
        throw new NotSupportedException($"The HDF5 superblock has version {this.Version}, and 3 is the latest known.");
    }

    if (driver >= 0) {
      var block = this.At(driver);
      block.Skip(8);
      this._RefuseDriver(Encoding.ASCII.GetString(block.Take(8)));
    }

    if (extension >= 0)
      foreach (var message in this.ReadHeader(extension))
        switch (message.Type) {
          case DriverMessage: {
            var body = message.Open();
            body.Skip(1);
            this._RefuseDriver(Encoding.ASCII.GetString(body.Take(8)));
            break;
          }
          case SharedTableMessage:
            this._ReadSharedTable(message.Open());
            break;
        }

    if (end > data.Length)
      throw new InvalidDataException($"The HDF5 file should have {end} bytes and has {data.Length}.");
  }

  public byte[] Data { get; }

  /// <summary>Where the superblock is, from which all addresses count. What is before it belongs to someone else.</summary>
  public int Base { get; }

  public int Version { get; }

  public int SizeOfOffsets { get; private set; }

  public int SizeOfLengths { get; private set; }

  /// <summary>The address of the header of the outermost group.</summary>
  public long Root { get; }

  /// <summary>Where the signature is, or -1. It is at the start, or at 512 and its doubles.</summary>
  public static int FindSignature(ReadOnlySpan<byte> data) {
    for (var at = 0L; at + Signature.Length <= data.Length; at = at == 0 ? 512 : at * 2)
      if (data[(int)at..].StartsWith(Signature))
        return (int)at;

    return -1;
  }

  private void _ReadSizes(Hdf5Cursor header) {
    (this.SizeOfOffsets, this.SizeOfLengths) = (header.Byte(), header.Byte());
    if (this.SizeOfOffsets is not (2 or 4 or 8) || this.SizeOfLengths is not (2 or 4 or 8))
      throw new NotSupportedException($"The HDF5 file has addresses of {this.SizeOfOffsets} and lengths of {this.SizeOfLengths} bytes.");
  }

  private void _RefuseDriver(string name) {
    if (name.StartsWith("NCSAfami", StringComparison.Ordinal) || name.StartsWith("NCSAmult", StringComparison.Ordinal))
      throw new NotSupportedException("The HDF5 file is spread over several files (family or multi driver), of which this is one.");
  }

  /// <summary>Everything from an address to the end of the file.</summary>
  public Hdf5Cursor At(long address) => this.At(address, this.Data.Length - this.Base - address);

  /// <summary>A number of bytes from an address on.</summary>
  public Hdf5Cursor At(long address, long length)
    => address >= 0 && length >= 0 && address <= this.Data.Length - this.Base - length
      ? new(this.Data, this.Base + (int)address, (int)length)
      : throw new InvalidDataException($"The HDF5 file has {this.Data.Length} bytes, and {length} of them should be at {address}.");

  // ------------------------------------------------------------------------------------------
  // Object headers
  // ------------------------------------------------------------------------------------------

  /// <summary>Reads all messages of an object, wherever the file has put them.</summary>
  public List<Hdf5Message> ReadHeader(long address) {
    var result = new List<Hdf5Message>();
    var blocks = new Queue<(long Address, long Length)>();
    var cursor = this.At(address);
    var isNew = cursor.Left >= 4 && this.Data.AsSpan(cursor.Position, 4).SequenceEqual("OHDR"u8);
    var hasOrder = false;
    if (isNew) {
      var start = cursor.Position;
      cursor.Skip(4);
      if (cursor.Byte() is not 2 and var version)
        throw new NotSupportedException($"The HDF5 object header at {address} has version {version}.");

      var flags = cursor.Byte();
      hasOrder = (flags & 4) != 0;
      cursor.Skip(((flags & 0x20) != 0 ? 16 : 0) + ((flags & 0x10) != 0 ? 4 : 0));
      var size = cursor.Length(1 << (flags & 3));
      this._ReadMessages(result, blocks, cursor, size, true, hasOrder);
      cursor.Verify(start);
    } else {
      if (cursor.Byte() is not 1 and var version)
        throw new InvalidDataException($"There is no HDF5 object at {address}, whose header would have version {version}.");

      cursor.Skip(1 + 2 + 4);
      var size = cursor.Int();
      cursor.Skip(4);
      this._ReadMessages(result, blocks, cursor, size, false, false);
    }

    var seen = new HashSet<long>();
    while (blocks.TryDequeue(out var block)) {
      if (!seen.Add(block.Address))
        throw new InvalidDataException($"The HDF5 object header at {address} goes on in a circle.");

      var part = this.At(block.Address, block.Length);
      if (!isNew) {
        this._ReadMessages(result, blocks, part, block.Length, false, false);
        continue;
      }

      var start = part.Position;
      part.Expect("OCHK"u8);
      this._ReadMessages(result, blocks, part, block.Length - 8, true, hasOrder);
      part.Verify(start);
    }

    return result;
  }

  private void _ReadMessages(List<Hdf5Message> result, Queue<(long, long)> blocks, Hdf5Cursor cursor, long size, bool isNew, bool hasOrder) {
    if (size > cursor.Left)
      throw new InvalidDataException($"An HDF5 object header should have {size} bytes, and {cursor.Left} are left.");

    var end = cursor.Position + size;
    var prefix = isNew ? hasOrder ? 6 : 4 : 8;

    // Less than a message may be left over; it is a gap.
    while (end - cursor.Position >= prefix) {
      var type = isNew ? cursor.Byte() : cursor.Short();
      var length = cursor.Short();
      var flags = cursor.Byte();
      cursor.Skip(isNew ? hasOrder ? 2 : 0 : 3);
      if (length > end - cursor.Position)
        throw new InvalidDataException($"An HDF5 message of type {type} runs out of its object header.");

      var message = new Hdf5Message(type, flags, this.Data, cursor.Position, length);
      cursor.Skip(length);
      if (type == ContinuationMessage) {
        var body = message.Open();
        blocks.Enqueue((body.Address(this.SizeOfOffsets), body.Length(this.SizeOfLengths)));
      } else if (type != 0)
        result.Add(message);
    }

    cursor.Skip(end - cursor.Position);
  }

  /// <summary>Fetches a message that lies elsewhere because several objects share it.</summary>
  public Hdf5Message Resolve(Hdf5Message message) => (message.Flags & 2) == 0 ? message : this.ReadShared(message.Open(), message.Type);

  /// <summary>Reads the place of a shared message, and the message there.</summary>
  public Hdf5Message ReadShared(Hdf5Cursor place, int type) {
    var version = place.Byte();
    var kind = place.Byte();
    switch (version) {
      case 1:
        place.Skip(6 + this.SizeOfLengths);
        break;
      case 2:
        break;
      case 3 when kind == 1: {
        if (!this._sharedHeaps.TryGetValue(type, out var heap))
          throw new InvalidDataException($"The HDF5 file has no heap for shared messages of type {type}.");

        var bytes = this.Heap(heap).Read(place.Take(8));
        return new(type, 0, bytes, 0, bytes.Length);
      }
      case 3:
        break;
      default:
        throw new NotSupportedException($"A shared HDF5 message has version {version}.");
    }

    var address = place.Address(this.SizeOfOffsets);
    foreach (var message in this.ReadHeader(address))
      if (message.Type == type)
        return (message.Flags & 2) == 0 ? message : throw new InvalidDataException($"The shared HDF5 message at {address} is shared from yet another place.");

    throw new InvalidDataException($"The HDF5 object at {address} lacks the message of type {type} it should share.");
  }

  private void _ReadSharedTable(Hdf5Cursor message) {
    message.Skip(1);
    var address = message.Address(this.SizeOfOffsets);
    var count = message.Byte();
    var table = this.At(address);
    var start = table.Position;
    table.Expect("SMTB"u8);
    for (var i = 0; i < count; ++i) {
      table.Skip(2);
      var types = table.Short();
      table.Skip(4 + 2 + 2 + 2 + this.SizeOfOffsets);
      var heap = table.Address(this.SizeOfOffsets);
      for (var type = 0; type < 16; ++type)
        if ((types >> type & 1) != 0)
          this._sharedHeaps[type] = heap;
    }

    table.Verify(start);
  }

  public Hdf5FractalHeap Heap(long address) {
    if (!this._heaps.TryGetValue(address, out var result))
      this._heaps[address] = result = new(this, address);

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Groups as they were before version 1.8
  // ------------------------------------------------------------------------------------------

  /// <summary>Walks a version 1 B-tree, and hands out the key before each of the lowest children, and that child.</summary>
  /// <param name="address">The topmost node.</param>
  /// <param name="type">0 for groups, 1 for chunks.</param>
  /// <param name="sizeOfKey">How many bytes a key has.</param>
  public IEnumerable<(Hdf5Cursor Key, long Child)> WalkTree(long address, int type, int sizeOfKey) {
    var stack = new Stack<(long Address, int Level)>();
    var seen = new HashSet<long>();
    stack.Push((address, -1));
    while (stack.TryPop(out var node)) {
      if (!seen.Add(node.Address))
        throw new InvalidDataException("An HDF5 B-tree contains itself.");

      var cursor = this.At(node.Address);
      cursor.Expect("TREE"u8);
      if (cursor.Byte() != type)
        throw new InvalidDataException($"The HDF5 B-tree at {node.Address} is of another type than {type}.");

      var level = cursor.Byte();
      if (node.Level >= 0 && level != node.Level)
        throw new InvalidDataException($"The HDF5 B-tree at {node.Address} has level {level} instead of {node.Level}.");

      var count = cursor.Short();
      cursor.Skip(2 * this.SizeOfOffsets);
      var children = new (Hdf5Cursor Key, long Child)[count];
      for (var i = 0; i < count; ++i) {
        var key = new Hdf5Cursor(this.Data, cursor.Position, sizeOfKey);
        cursor.Skip(sizeOfKey);
        children[i] = (key, cursor.Address(this.SizeOfOffsets));
      }

      if (level == 0)
        foreach (var child in children)
          yield return child;
      else
        for (var i = children.Length - 1; i >= 0; --i)
          stack.Push((children[i].Child, level - 1));
    }
  }

  /// <summary>Lists the members of a group from its symbol table: names with an address, or with the path of a soft link.</summary>
  public IEnumerable<(string Name, long Address, string? Path)> ReadSymbols(Hdf5Cursor message) {
    var tree = message.Address(this.SizeOfOffsets);
    var heap = this.At(message.Address(this.SizeOfOffsets));
    heap.Expect("HEAP"u8);
    heap.Skip(4);
    var size = heap.Length(this.SizeOfLengths);
    heap.Skip(this.SizeOfLengths);
    var names = heap.Address(this.SizeOfOffsets);
    string Name(long at) => at <= size ? this.At(names + at, size - at).Name() : throw new InvalidDataException("A name lies outside the heap of its HDF5 group.");

    if (tree < 0)
      yield break;

    foreach (var (_, address) in this.WalkTree(tree, 0, this.SizeOfLengths)) {
      var node = this.At(address);
      node.Expect("SNOD"u8);
      node.Skip(2);
      for (var count = node.Short(); count > 0; --count) {
        var name = Name(node.Length(this.SizeOfOffsets));
        var target = node.Address(this.SizeOfOffsets);
        var kind = node.Int();
        node.Skip(4);
        var scratch = node.Take(16);
        yield return kind == 2 ? (name, -1, Name(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(scratch))) : (name, target, null);
      }
    }
  }

  // ------------------------------------------------------------------------------------------
  // Values of varying length
  // ------------------------------------------------------------------------------------------

  /// <summary>Fetches an object from a collection of the global heap, where values of varying length and regions are.</summary>
  public byte[] ReadGlobal(long address, int index) {
    if (address <= 0 && index == 0)
      return [];

    if (!this._collections.TryGetValue(address, out var objects)) {
      objects = [];
      var cursor = this.At(address);
      var start = cursor.Position;
      cursor.Expect("GCOL"u8);
      cursor.Skip(4);
      var size = cursor.Length(this.SizeOfLengths);
      if (size > this.Data.Length - start)
        throw new InvalidDataException($"The HDF5 heap at {address} should have {size} bytes.");

      var header = 8 + this.SizeOfLengths;
      while (start + size - cursor.Position >= header) {
        var number = cursor.Short();
        cursor.Skip(6);
        var length = cursor.Length(this.SizeOfLengths);

        // Number 0 is what is free, up to the end.
        if (number == 0)
          break;

        objects[number] = (cursor.Position, (int)Math.Min(length, int.MaxValue));
        cursor.Skip(length);
        cursor.Align(start);
      }

      this._collections[address] = objects;
    }

    return objects.TryGetValue(index, out var place)
      ? this.Data.AsSpan(place.Start, place.Length).ToArray()
      : throw new InvalidDataException($"The HDF5 heap at {address} has no object {index}.");
  }
}
