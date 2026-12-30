using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>Writes HDF5 files that version 1.8 of the library and everything since can read.</summary>
/// <remarks>
/// The superblock has version 2 and the object headers too, with their checksums. Datasets are in one piece, or in
/// chunks with a version 1 B-tree where they were in chunks before or can grow. Whatever they were compressed with,
/// they are written with Shuffle and Deflate. Types, attributes, links, references, comments and the user block are kept.
/// </remarks>
public static class Hdf5Writer {

  /// <summary>Writes a file into bytes.</summary>
  /// <exception cref="NotSupportedException">Something in the file cannot be read, or needs structures that are not written.</exception>
  public static byte[] ToBytes(Hdf5File file) {
    ArgumentNullException.ThrowIfNull(file);
    var block = file.UserBlock;
    return block.Length == 0 || block.Length >= 512 && BitOperations.IsPow2(block.Length)
      ? new _Writing(block).Write(file.Root)
      : throw new ArgumentException($"A user block has 512 bytes or a power of two above that, not {block.Length}.", nameof(file));
  }

  /// <summary>Collects the fields of a message.</summary>
  private sealed class _Fields {
    private readonly MemoryStream _bytes = new();

    public int Length => (int)this._bytes.Length;

    public _Fields Byte(int value) {
      this._bytes.WriteByte((byte)value);
      return this;
    }

    /// <summary>Writes the lowest bytes of a number, lowest first.</summary>
    public _Fields Number(long value, int size) {
      for (var i = 0; i < size; ++i)
        this._bytes.WriteByte((byte)(value >> 8 * i));

      return this;
    }

    public _Fields Bytes(ReadOnlySpan<byte> value) {
      this._bytes.Write(value);
      return this;
    }

    public byte[] ToArray() => this._bytes.ToArray();
  }

  /// <summary>A file while it is made.</summary>
  private sealed class _Writing(byte[] userBlock) {

    private const long _NOWHERE = -1;

    /// <summary>How many children a node of a chunk index has room for, which is twice what the library takes for granted.</summary>
    private const int _CHILDREN = 64;

    /// <summary>The smallest global heap there may be. One that has to hold more in one piece is larger.</summary>
    private const int _SIZE_OF_HEAP = 4096;

    /// <summary>The file from the superblock on, as addresses count from there.</summary>
    private readonly MemoryStream _out = new();

    private readonly Dictionary<ulong, long> _addresses = [];
    private readonly Dictionary<Hdf5Object, int> _linkCounts = [];
    private readonly List<byte[]> _heap = [];
    private long _heapAddress = _NOWHERE;
    private int _heapSize;
    private int _heapRoom;

    public byte[] Write(Hdf5Group root) {
      Hdf5Object[] objects = [root, .. root.Descend()];
      this._linkCounts[root] = 1;
      foreach (var link in objects.OfType<Hdf5Group>().SelectMany(static g => g.Links))
        if (link.Target is { } target)
          this._linkCounts[target] = this._linkCounts.GetValueOrDefault(target) + 1;

      // The size of a header does not depend on the addresses in it, so all headers get their place first.
      const int sizeOfSuperblock = 48;
      this._out.SetLength(sizeOfSuperblock);
      var sizes = new int[objects.Length];
      for (var i = 0; i < objects.Length; ++i) {
        var header = this._Header(objects[i], _Layout(objects[i], _NOWHERE, 0), false);
        sizes[i] = header.Length;
        if (!this._addresses.TryAdd(objects[i].Id, this._Reserve(header.Length)))
          throw new NotSupportedException("Objects that were read from different HDF5 files cannot be written into one.");
      }

      for (var i = 0; i < objects.Length; ++i) {
        var layout = objects[i] is Hdf5Dataset dataset ? this._WriteValues(dataset) : null;
        var header = this._Header(objects[i], layout, true);
        if (header.Length != sizes[i])
          throw new InvalidOperationException("An HDF5 header changed its size while it was written.");

        this._Patch(this._addresses[objects[i].Id], header);
      }

      this._CloseHeap();
      var start = new _Fields().Bytes(Hdf5Storage.Signature).Byte(2).Byte(8).Byte(8).Byte(0)
        .Number(userBlock.Length, 8).Number(_NOWHERE, 8).Number(userBlock.Length + this._out.Length, 8).Number(this._addresses[root.Id], 8);
      this._Patch(0, _Sealed(start));
      return [.. userBlock, .. this._out.GetBuffer().AsSpan(0, (int)this._out.Length)];
    }

    // ----------------------------------------------------------------------------------------
    // Places
    // ----------------------------------------------------------------------------------------

    /// <summary>Makes room at the end, at a multiple of eight bytes.</summary>
    private long _Reserve(long size) {
      var address = this._out.Length + 7 & ~7L;
      if (address + size > Array.MaxLength - userBlock.Length)
        throw new NotSupportedException("The HDF5 file would have more bytes than fit into one array.");

      this._out.SetLength(address + size);
      return address;
    }

    private long _Append(ReadOnlySpan<byte> data) {
      var address = this._Reserve(data.Length);
      this._Patch(address, data);
      return address;
    }

    private void _Patch(long address, ReadOnlySpan<byte> data) {
      this._out.Position = address;
      this._out.Write(data);
    }

    private static byte[] _Sealed(_Fields fields) => fields.Number(Hdf5Checksum.Lookup3(fields.ToArray()), 4).ToArray();

    // ----------------------------------------------------------------------------------------
    // Headers
    // ----------------------------------------------------------------------------------------

    /// <param name="item">What the header is for.</param>
    /// <param name="layout">Where its values are, for a dataset.</param>
    /// <param name="isFinal">Whether all addresses are known, and lists of varying length are to be stored.</param>
    private byte[] _Header(Hdf5Object item, byte[]? layout, bool isFinal) {
      var body = new _Fields();
      void Add(int type, byte[] message, int flags = 0) {
        if (message.Length > ushort.MaxValue)
          throw new NotSupportedException($"Something about the HDF5 object {item.Path} has {message.Length} bytes; more than {ushort.MaxValue} are not written.");

        body.Byte(type).Number(message.Length, 2).Byte(flags).Bytes(message);
      }

      switch (item) {
        case Hdf5Group group:
          // The order of the links is kept, for which each has a number.
          Add(Hdf5Storage.LinkInfoMessage, new _Fields().Byte(0).Byte(1).Number(group.Links.Count, 8).Number(_NOWHERE, 8).Number(_NOWHERE, 8).ToArray());
          Add(Hdf5Storage.GroupInfoMessage, [0, 0]);
          for (var i = 0; i < group.Links.Count; ++i)
            Add(Hdf5Storage.LinkMessage, this._Link(item, group.Links[i], i, isFinal));

          break;
        case Hdf5Dataset dataset: {
          Add(Hdf5Storage.DataspaceMessage, _Space(dataset.Dimensions, dataset.MaximumDimensions));
          Add(Hdf5Storage.DatatypeMessage, dataset.Type.Encoded, 1);

          // Room is made when values are written, which for chunks is one by one, and only fills up where there is a value to fill with.
          var fill = new _Fields().Byte(3).Byte((_ChunkOf(dataset) != null ? 3 : 2) | (dataset.IsNeverFilled ? 1 : 2) << 2 | (dataset.FillValue != null ? 0x20 : 0));
          if (dataset.FillValue is { } value)
            fill.Number(value.Length, 4).Bytes(this._Moved(dataset.Type, value, dataset.Layout?.Storage, isFinal));

          Add(Hdf5Storage.FillValueMessage, fill.ToArray());
          Add(Hdf5Storage.LayoutMessage, layout!);
          if (_FiltersOf(dataset) is { Count: > 0 } filters) {
            var message = new _Fields().Byte(2).Byte(filters.Count);
            foreach (var (id, parameters) in filters) {
              message.Number(id, 2).Number(0, 2).Number(parameters.Length, 2);
              foreach (var parameter in parameters)
                message.Number(parameter, 4);
            }

            Add(Hdf5Storage.FilterMessage, message.ToArray());
          }

          break;
        }
        case Hdf5NamedType named:
          Add(Hdf5Storage.DatatypeMessage, named.Type.Encoded, 1);
          break;
      }

      // The library counts no attributes where nothing says that there are any, though it finds them by their names.
      if (item.Attributes.Count > 0)
        Add(Hdf5Storage.AttributeInfoMessage, new _Fields().Byte(0).Byte(0).Number(_NOWHERE, 8).Number(_NOWHERE, 8).ToArray());
      foreach (var attribute in item.Attributes)
        Add(Hdf5Storage.AttributeMessage, this._Attribute(attribute, isFinal));
      foreach (var (type, data) in item.Notes)
        Add(type, data);
      if (this._linkCounts[item] is > 1 and var count)
        Add(Hdf5Storage.ReferenceCountMessage, new _Fields().Byte(0).Number(count, 4).ToArray());

      return _Sealed(new _Fields().Bytes("OHDR"u8).Byte(2).Byte(2).Number(body.Length, 4).Bytes(body.ToArray()));
    }

    private byte[] _Link(Hdf5Object group, Hdf5Link link, int order, bool isFinal) {
      var name = Encoding.UTF8.GetBytes(link.Name);
      if (name.Length is 0 or > ushort.MaxValue || link.Name.Contains('/'))
        throw new ArgumentException($"The HDF5 group {group.Path} has a link called \"{link.Name}\".");

      // The name's length in two bytes, the number, the kind where it is not a plain one, and the name in UTF-8.
      var kind = link.Target != null ? 0 : link.File != null ? 64 : link.SoftPath != null ? 1 : throw new NotSupportedException($"The HDF5 link {link.Name} in {group.Path} is of a kind that is not written.");
      var result = new _Fields().Byte(1).Byte(1 | 4 | 0x10 | (kind != 0 ? 8 : 0));
      if (kind != 0)
        result.Byte(kind);

      result.Number(order, 8).Byte(1).Number(name.Length, 2).Bytes(name);
      if (link.Target is { } target)
        return result.Number(isFinal ? this._addresses[target.Id] : 0, 8).ToArray();

      var path = Encoding.UTF8.GetBytes(link.SoftPath!);
      byte[] place = link.File != null ? [0, .. Encoding.UTF8.GetBytes(link.File), 0, .. path, 0] : path;
      return result.Number(place.Length, 2).Bytes(place).ToArray();
    }

    private byte[] _Attribute(Hdf5Attribute attribute, bool isFinal) {
      byte[] name = [.. Encoding.UTF8.GetBytes(attribute.Name), 0];
      var type = attribute.Type.Encoded;
      var space = _Space(attribute.Dimensions, null);
      return new _Fields().Byte(3).Byte(0).Number(name.Length, 2).Number(type.Length, 2).Number(space.Length, 2).Byte(1)
        .Bytes(name).Bytes(type).Bytes(space).Bytes(this._Moved(attribute.Type, attribute.Data, attribute.Storage, isFinal)).ToArray();
    }

    private static byte[] _Space(IReadOnlyList<long>? dimensions, IReadOnlyList<long>? maximum) {
      var result = new _Fields().Byte(2).Byte(dimensions?.Count ?? 0).Byte(maximum != null ? 1 : 0).Byte(dimensions == null ? 2 : dimensions.Count > 0 ? 1 : 0);
      foreach (var length in (dimensions ?? []).Concat(maximum ?? []))
        result.Number(length, 8);

      return result.ToArray();
    }

    // ----------------------------------------------------------------------------------------
    // Values
    // ----------------------------------------------------------------------------------------

    /// <summary>The size of the chunks, or <c>null</c> where the values are in one piece.</summary>
    private static long[]? _ChunkOf(Hdf5Dataset dataset) {
      if (dataset.Dimensions is not { Count: > 0 } dimensions)
        return null;
      if (dataset.ChunkDimensions is { } chunk)
        return chunk.Count == dimensions.Count && chunk.All(static c => c is > 0 and <= uint.MaxValue) ? [.. chunk] : throw new ArgumentException($"The HDF5 dataset {dataset.Path} has {dimensions.Count} dimensions and impossible chunks.");

      // Only chunks let a dataset grow or be compressed.
      return dataset.MaximumDimensions != null || dataset.Filters.Count > 0 ? [.. dimensions.Select(static d => Math.Clamp(d, 1, uint.MaxValue))] : null;
    }

    private static List<(int Id, uint[] Parameters)> _FiltersOf(Hdf5Dataset dataset) {
      var result = new List<(int, uint[])>();
      if (_ChunkOf(dataset) == null)
        return result;
      if (dataset.Filters.Any(static f => f.Id != Hdf5Filter.Fletcher32)) {
        if (dataset.Type.Size > 1)
          result.Add((Hdf5Filter.Shuffle, [(uint)dataset.Type.Size]));

        result.Add((Hdf5Filter.Deflate, [6]));
      }

      if (dataset.Filters.Any(static f => f.Id == Hdf5Filter.Fletcher32))
        result.Add((Hdf5Filter.Fletcher32, []));

      return result;
    }

    private static byte[]? _Layout(Hdf5Object item, long address, long size) {
      if (item is not Hdf5Dataset dataset)
        return null;
      if (_ChunkOf(dataset) is not { } chunk)
        return new _Fields().Byte(3).Byte(1).Number(address, 8).Number(size, 8).ToArray();

      var result = new _Fields().Byte(3).Byte(2).Byte(chunk.Length + 1).Number(address, 8);
      foreach (var length in chunk.Append(dataset.Type.Size))
        result.Number(length, 4);

      return result.ToArray();
    }

    /// <summary>Writes the values, and gives the message that says where they are.</summary>
    private byte[] _WriteValues(Hdf5Dataset dataset) {
      var data = this._Moved(dataset.Type, dataset.ReadData(), dataset.Layout?.Storage, true);
      if (data.Length == 0)
        return _Layout(dataset, _NOWHERE, 0)!;
      if (_ChunkOf(dataset) is not { } chunk)
        return _Layout(dataset, this._Append(data), data.Length)!;

      var size = chunk.Aggregate((Int128)dataset.Type.Size, static (product, length) => Int128.Min(product * length, long.MaxValue));
      if (size > Array.MaxLength)
        throw new NotSupportedException($"The HDF5 dataset {dataset.Path} has chunks of {size} bytes.");

      return _Layout(dataset, this._WriteChunks(dataset, data, chunk, (int)size), 0)!;
    }

    private long _WriteChunks(Hdf5Dataset dataset, byte[] data, long[] chunk, int size) {
      var dimensions = dataset.Dimensions!;
      var rank = chunk.Length;
      var filters = _FiltersOf(dataset);
      var place = new long[rank];
      var entries = new List<(byte[] Key, long Address)>();
      for (var isDone = false; !isDone;) {
        var bytes = _Cut(dataset, data, chunk, place, size);
        foreach (var (id, _) in filters)
          bytes = id switch {
            Hdf5Filter.Shuffle => Hdf5Filter.DoShuffle(bytes, dataset.Type.Size),
            Hdf5Filter.Deflate => Hdf5Filter.Compress(bytes),
            _ => new _Fields().Bytes(bytes).Number(Hdf5Checksum.Fletcher32(bytes), 4).ToArray(),
          };

        entries.Add((_Key(place, bytes.Length), this._Append(bytes)));

        // On to the next chunk, the last dimension fastest.
        var axis = rank - 1;
        for (; axis >= 0; --axis) {
          place[axis] += chunk[axis];
          if (place[axis] < dimensions[axis])
            break;

          place[axis] = 0;
        }

        isDone = axis < 0;
      }

      // Behind the last chunk, where the last key has to be.
      var end = _Key([.. dimensions.Select((d, i) => ((d - 1) / chunk[i] + 1) * chunk[i])], 0);
      return this._WriteTree(entries, end);
    }

    private static byte[] _Key(long[] place, int size) {
      var result = new _Fields().Number(size, 4).Number(0, 4);
      foreach (var at in place)
        result.Number(at, 8);

      return result.Number(0, 8).ToArray();
    }

    /// <summary>Copies the values of one chunk; what lies outside of the dataset is zero.</summary>
    private static byte[] _Cut(Hdf5Dataset dataset, byte[] data, long[] chunk, long[] place, int size) {
      var dimensions = dataset.Dimensions!;
      var rank = chunk.Length;
      var result = new byte[size];
      var lengths = new long[rank];
      for (var i = 0; i < rank; ++i)
        lengths[i] = Math.Min(chunk[i], dimensions[i] - place[i]);

      var row = (int)(lengths[^1] * dataset.Type.Size);
      var at = new long[rank];
      for (var isDone = false; !isDone;) {
        var (from, to) = (0L, 0L);
        for (var i = 0; i < rank; ++i)
          (from, to) = (from * dimensions[i] + place[i] + at[i], to * chunk[i] + at[i]);

        data.AsSpan((int)(from * dataset.Type.Size), row).CopyTo(result.AsSpan((int)(to * dataset.Type.Size)));
        var axis = rank - 2;
        for (; axis >= 0; --axis) {
          if (++at[axis] < lengths[axis])
            break;

          at[axis] = 0;
        }

        isDone = axis < 0;
      }

      return result;
    }

    /// <summary>Writes a version 1 B-tree, from the leaves up, and gives the address of its root.</summary>
    private long _WriteTree(List<(byte[] Key, long Address)> entries, byte[] end) {
      for (var level = 0; ; ++level) {
        var nodes = entries.Chunk(_CHILDREN).ToArray();
        var size = 24 + _CHILDREN * 8 + (_CHILDREN + 1) * end.Length;
        var addresses = nodes.Select(_ => this._Reserve(size)).ToArray();
        for (var i = 0; i < nodes.Length; ++i) {
          var node = new _Fields().Bytes("TREE"u8).Byte(1).Byte(level).Number(nodes[i].Length, 2)
            .Number(i > 0 ? addresses[i - 1] : _NOWHERE, 8).Number(i + 1 < nodes.Length ? addresses[i + 1] : _NOWHERE, 8);
          foreach (var (key, address) in nodes[i])
            node.Bytes(key).Number(address, 8);

          this._Patch(addresses[i], node.Bytes(i + 1 < nodes.Length ? nodes[i + 1][0].Key : end).ToArray());
        }

        if (nodes.Length == 1)
          return addresses[0];

        entries = [.. nodes.Select((n, i) => (n[0].Key, addresses[i]))];
      }
    }

    // ----------------------------------------------------------------------------------------
    // Values that point elsewhere
    // ----------------------------------------------------------------------------------------

    private static bool _Points(Hdf5DataType type) => type.Class switch {
      Hdf5TypeClass.VariableLength or Hdf5TypeClass.Reference => true,
      Hdf5TypeClass.Compound => type.Members.Any(static m => _Points(m.Type)),
      Hdf5TypeClass.Array => _Points(type.Base!),
      _ => false,
    };

    /// <summary>Lets references and lists of varying length point to where things are in the new file.</summary>
    private byte[] _Moved(Hdf5DataType type, byte[] data, Hdf5Storage? storage, bool isFinal) {
      if (!isFinal || !_Points(type))
        return data;

      var result = (byte[])data.Clone();
      for (var at = 0; at + type.Size <= result.Length; at += type.Size)
        this._Move(type, result.AsSpan(at, type.Size), storage);

      return result;
    }

    private void _Move(Hdf5DataType type, Span<byte> value, Hdf5Storage? storage) {
      switch (type.Class) {
        case Hdf5TypeClass.Compound:
          foreach (var member in type.Members)
            if (_Points(member.Type))
              this._Move(member.Type, value.Slice(member.Offset, member.Type.Size), storage);

          break;
        case Hdf5TypeClass.Array:
          var element = type.Base!;
          for (var at = 0; at < type.Size; at += element.Size)
            this._Move(element, value.Slice(at, element.Size), storage);

          break;
        case Hdf5TypeClass.VariableLength when type.Size == 16: {
          var list = Hdf5Numbers.ReadList(storage, type, value);
          if (list.Length == 0) {
            value.Clear();
            break;
          }

          var (address, index) = this._Keep(this._Moved(type.Base!, list, storage, true));
          BinaryPrimitives.WriteInt64LittleEndian(value[4..], address);
          BinaryPrimitives.WriteInt32LittleEndian(value[12..], index);
          break;
        }
        case Hdf5TypeClass.Reference when type is { IsObjectReference: true, Size: 8 }:
          BinaryPrimitives.WriteInt64LittleEndian(value, this._AddressOf(BinaryPrimitives.ReadUInt64LittleEndian(value)));
          break;
        case Hdf5TypeClass.Reference when type is { IsRegionReference: true, Size: 12 }: {
          var place = BinaryPrimitives.ReadInt64LittleEndian(value);
          if (place is 0 or _NOWHERE || storage == null) {
            value.Clear();
            break;
          }

          // The dataset, and which part of it.
          var region = storage.ReadGlobal(place, BinaryPrimitives.ReadInt32LittleEndian(value[8..])).AsSpan().ToArray();
          if (region.Length < 8)
            throw new InvalidDataException("An HDF5 reference to a part of a dataset is too short.");

          BinaryPrimitives.WriteInt64LittleEndian(region, this._AddressOf(BinaryPrimitives.ReadUInt64LittleEndian(region)));
          var (address, index) = this._Keep(region);
          BinaryPrimitives.WriteInt64LittleEndian(value, address);
          BinaryPrimitives.WriteInt32LittleEndian(value[8..], index);
          break;
        }
        case Hdf5TypeClass.VariableLength or Hdf5TypeClass.Reference:
          throw new NotSupportedException($"HDF5 references or lists of {type.Size} bytes, of a newer or smaller kind, are not written.");
      }
    }

    /// <summary>Finds where an object is now; what is not in the file any more becomes a reference to nothing.</summary>
    private long _AddressOf(ulong id) => this._addresses.GetValueOrDefault(id);

    /// <summary>Puts bytes into a global heap, and gives the address of the heap and the number in it.</summary>
    private (long Address, int Index) _Keep(byte[] data) {
      var size = 16 + (data.Length + 7 & ~7);
      if (this._heapAddress != _NOWHERE && this._heapSize + size > this._heapRoom)
        this._CloseHeap();

      // Nothing else is written until the heap is closed but behind the room it has.
      if (this._heapAddress == _NOWHERE) {
        this._heapRoom = Math.Max(_SIZE_OF_HEAP, 16 + size);
        this._heapAddress = this._Reserve(this._heapRoom);
        this._heapSize = 16;
      }

      this._heap.Add(data);
      this._heapSize += size;
      return (this._heapAddress, this._heap.Count);
    }

    private void _CloseHeap() {
      if (this._heapAddress == _NOWHERE)
        return;

      var result = new _Fields().Bytes("GCOL"u8).Number(1, 4).Number(this._heapRoom, 8);
      for (var i = 0; i < this._heap.Count; ++i)
        result.Number(i + 1, 2).Number(0, 2).Number(0, 4).Number(this._heap[i].Length, 8).Bytes(this._heap[i]).Bytes(new byte[-this._heap[i].Length & 7]);

      // What is left is an object with the number 0, if there is room to say so.
      if (this._heapRoom - this._heapSize >= 16)
        result.Number(0, 8).Number(this._heapRoom - this._heapSize, 8);

      this._Patch(this._heapAddress, result.ToArray());
      this._heap.Clear();
      this._heapAddress = _NOWHERE;
    }
  }
}
