using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>Reads HDF5 files of all versions of the format: superblocks 0 to 3, object headers 1 and 2, all kinds of groups and of chunk indexes.</summary>
public static class Hdf5Reader {

  /// <summary>Reads a file.</summary>
  public static Hdf5File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("HDF5 file not found.", file.FullName);

    return _Read(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a file from its bytes.</summary>
  public static Hdf5File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a file from its bytes.</summary>
  /// <remarks>The values of the datasets are only looked at when they are asked for.</remarks>
  public static Hdf5File FromSpan(ReadOnlySpan<byte> data) => Hdf5Storage.FindSignature(data) >= 0
    ? _Read(data.ToArray())
    : throw new InvalidDataException("There is no HDF5 signature in the file.");

  /// <summary>Reads a file from a stream.</summary>
  public static Hdf5File FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return _Read(copy.ToArray());
  }

  private static Hdf5File _Read(byte[] data) {
    var storage = new Hdf5Storage(data);
    var objects = new Dictionary<long, Hdf5Object>();
    var pending = new Queue<(Hdf5Group Group, List<Hdf5Message> Header)>();
    Hdf5Object Get(long address) {
      if (objects.TryGetValue(address, out var known))
        return known;

      var header = storage.ReadHeader(address);
      var result = objects[address] = _ReadObject(storage, address, header);
      if (result is Hdf5Group group)
        pending.Enqueue((group, header));

      return result;
    }

    if (Get(storage.Root) is not Hdf5Group root)
      throw new InvalidDataException("An HDF5 file does not begin with a group.");

    while (pending.TryDequeue(out var next))
      next.Group.Links = [.. _ReadLinks(storage, next.Header).Select(l => l.Address is { } address ? new Hdf5Link(l.Name, Get(address)) : new(l.Name, null, l.Path, l.File))];

    // The first path by which one gets there; a group may be inside itself.
    NameAll(root);
    return new() { Version = storage.Version, UserBlock = data[..storage.Base], Root = root };
  }

  internal static void NameAll(Hdf5Group root) {
    root.Path = "/";
    var seen = new HashSet<Hdf5Object> { root };
    var pending = new Stack<Hdf5Group>([root]);
    while (pending.TryPop(out var group)) {
      var inner = new List<Hdf5Group>();
      foreach (var link in group.Links)
        if (link.Target is { } target && seen.Add(target)) {
          target.Path = (group.Path == "/" ? "" : group.Path) + "/" + link.Name;
          if (target is Hdf5Group next)
            inner.Add(next);
        }

      for (var i = inner.Count - 1; i >= 0; --i)
        pending.Push(inner[i]);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Objects
  // ------------------------------------------------------------------------------------------

  private static Hdf5Object _ReadObject(Hdf5Storage storage, long address, List<Hdf5Message> header) {
    var attributes = _ReadAttributes(storage, header);
    var notes = header.Where(static m => m.Type is Hdf5Storage.CommentMessage or Hdf5Storage.ModificationTimeMessage).Select(static m => (m.Type, m.ToArray())).ToArray();
    Hdf5Message? Find(int type) => header.FindIndex(m => m.Type == type) is >= 0 and var at ? storage.Resolve(header[at]) : null;

    if (Find(Hdf5Storage.LayoutMessage) is { } layout) {
      if (Find(Hdf5Storage.DatatypeMessage) is not { } type || Find(Hdf5Storage.DataspaceMessage) is not { } space)
        throw new InvalidDataException($"The HDF5 dataset at {address} lacks its type or its size.");

      var (dimensions, maximum) = _ReadSpace(storage, space.Open());
      var place = new Hdf5Layout(storage, layout.Open(), Find(Hdf5Storage.ExternalFilesMessage) != null);
      return new Hdf5Dataset {
        Id = (ulong)address, Attributes = attributes, Notes = notes,
        Type = Hdf5DataType.Read(type.Open()), Dimensions = dimensions, MaximumDimensions = maximum, Layout = place, ChunkDimensions = place.ChunkDimensions,
        Filters = Find(Hdf5Storage.FilterMessage) is { } filters ? Hdf5Filter.ReadAll(filters.Open()) : [],
        FillValue = Find(Hdf5Storage.FillValueMessage) is { } fill ? _ReadFill(fill.Open()) : Find(Hdf5Storage.OldFillValueMessage) is { } old ? _ReadOldFill(old.Open()) : null,
        IsNeverFilled = Find(Hdf5Storage.FillValueMessage) is { } when && _IsNeverFilled(when.Open()),
      };
    }

    return Find(Hdf5Storage.DatatypeMessage) is { } named
      ? new Hdf5NamedType { Id = (ulong)address, Attributes = attributes, Notes = notes, Type = Hdf5DataType.Read(named.Open()) }
      : new Hdf5Group { Id = (ulong)address, Attributes = attributes, Notes = notes };
  }

  private static (long[]? Dimensions, long[]? Maximum) _ReadSpace(Hdf5Storage storage, Hdf5Cursor message) {
    var version = message.Byte();
    var rank = message.Byte();
    var flags = message.Byte();
    switch (version) {
      case 1:
        message.Skip(5);
        break;
      case 2:
        if (message.Byte() == 2)
          return (null, null);

        break;
      default:
        throw new NotSupportedException($"An HDF5 dataspace has version {version}.");
    }

    if (rank > 32)
      throw new InvalidDataException($"An HDF5 array has {rank} dimensions, and 32 is the most there can be.");

    var dimensions = new long[rank];
    for (var i = 0; i < rank; ++i)
      dimensions[i] = message.Length(storage.SizeOfLengths);
    if ((flags & 1) == 0)
      return (dimensions, null);

    var maximum = new long[rank];
    for (var i = 0; i < rank; ++i) {
      maximum[i] = message.Address(storage.SizeOfLengths);
      if (maximum[i] >= 0 && maximum[i] < dimensions[i])
        throw new InvalidDataException($"An HDF5 array is {dimensions[i]} long and can be {maximum[i]} at most.");
    }

    return (dimensions, maximum.SequenceEqual(dimensions) ? null : maximum);
  }

  private static byte[]? _ReadFill(Hdf5Cursor message) {
    var version = message.Byte();
    if (version is 1 or 2) {
      message.Skip(2);
      return message.Byte() != 0 ? _ReadOldFill(message) : null;
    }

    if (version != 3)
      throw new NotSupportedException($"An HDF5 fill value has version {version}.");

    return (message.Byte() & 0x20) != 0 ? _ReadOldFill(message) : null;
  }

  /// <summary>When values are filled in: 0 as soon as there is room for them, 1 never, 2 where there is something to fill with.</summary>
  private static bool _IsNeverFilled(Hdf5Cursor message) {
    if (message.Byte() == 3)
      return (message.Byte() >> 2 & 3) == 1;

    message.Skip(1);
    return message.Byte() == 1;
  }

  private static byte[]? _ReadOldFill(Hdf5Cursor message) => message.Int() is > 0 and <= int.MaxValue and var size ? message.Take(size).ToArray() : null;

  // ------------------------------------------------------------------------------------------
  // Attributes
  // ------------------------------------------------------------------------------------------

  private static Hdf5Attribute[] _ReadAttributes(Hdf5Storage storage, List<Hdf5Message> header) {
    var result = new List<Hdf5Attribute>();
    foreach (var message in header)
      switch (message.Type) {
        case Hdf5Storage.AttributeMessage:
          result.Add(_ReadAttribute(storage, storage.Resolve(message).Open()));
          break;
        case Hdf5Storage.AttributeInfoMessage: {
          // Many attributes are in a heap, and a tree lists them.
          var info = message.Open();
          info.Skip(1);
          info.Skip((info.Byte() & 1) != 0 ? 2 : 0);
          var (heap, tree) = (info.Address(storage.SizeOfOffsets), info.Address(storage.SizeOfOffsets));
          if (heap < 0 || tree < 0)
            break;

          foreach (var record in new Hdf5Tree(storage, tree).Records().OrderBy(static r => _OrderOf(r))) {
            var id = record.Open();
            var place = id.Take(8);
            var bytes = (id.Byte() & 2) != 0
              ? storage.ReadShared(_SharedPlace(place), Hdf5Storage.AttributeMessage).ToArray()
              : storage.Heap(heap).Read(place);
            result.Add(_ReadAttribute(storage, new(bytes)));
          }

          break;
        }
      }

    return [.. result];
  }

  /// <summary>The order in which an attribute was made stands behind its identifier and flags.</summary>
  private static ulong _OrderOf(Hdf5Message record) {
    var body = record.Open();
    body.Skip(9);
    return body.Number(4);
  }

  private static Hdf5Cursor _SharedPlace(ReadOnlySpan<byte> id) => new([3, 1, .. id]);

  private static Hdf5Attribute _ReadAttribute(Hdf5Storage storage, Hdf5Cursor message) {
    var version = message.Byte();
    if (version is not (1 or 2 or 3))
      throw new NotSupportedException($"An HDF5 attribute has version {version}.");

    var flags = message.Byte();
    var (sizeOfName, sizeOfType, sizeOfSpace) = (message.Short(), message.Short(), message.Short());
    message.Skip(version == 3 ? 1 : 0);
    ReadOnlySpan<byte> Part(int size) {
      var start = message.Position;
      var part = message.Take(size);
      if (version == 1)
        message.Align(start);

      return part;
    }

    var name = Part(sizeOfName);
    var end = name.IndexOf((byte)0);
    var type = new Hdf5Cursor(Part(sizeOfType).ToArray());
    var space = new Hdf5Cursor(Part(sizeOfSpace).ToArray());
    if (version > 1 && (flags & 1) != 0)
      type = storage.ReadShared(type, Hdf5Storage.DatatypeMessage).Open();
    if (version > 1 && (flags & 2) != 0)
      space = storage.ReadShared(space, Hdf5Storage.DataspaceMessage).Open();

    var what = Hdf5DataType.Read(type);
    var (dimensions, _) = _ReadSpace(storage, space);
    var size = dimensions?.Aggregate((Int128)what.Size, static (product, length) => Int128.Min(product * length, long.MaxValue)) ?? 0;
    return new() {
      Storage = storage, Name = Encoding.UTF8.GetString(end < 0 ? name : name[..end]), Type = what, Dimensions = dimensions,
      Data = message.Take((long)size).ToArray(),
    };
  }

  // ------------------------------------------------------------------------------------------
  // Links
  // ------------------------------------------------------------------------------------------

  private readonly record struct _Link(string Name, long? Address, string? Path, string? File, ulong Order);

  private static IEnumerable<_Link> _ReadLinks(Hdf5Storage storage, List<Hdf5Message> header) {
    var result = new List<_Link>();
    foreach (var message in header)
      switch (message.Type) {
        case Hdf5Storage.SymbolTableMessage:
          result.AddRange(storage.ReadSymbols(message.Open()).Select(static s => new _Link(s.Name, s.Path == null ? s.Address : null, s.Path, null, 0)));
          break;
        case Hdf5Storage.LinkMessage:
          result.Add(_ReadLink(storage, message.Open()));
          break;
        case Hdf5Storage.LinkInfoMessage: {
          var info = message.Open();
          info.Skip(1);
          info.Skip((info.Byte() & 1) != 0 ? 8 : 0);
          var (heap, tree) = (info.Address(storage.SizeOfOffsets), info.Address(storage.SizeOfOffsets));
          if (heap < 0 || tree < 0)
            break;

          foreach (var record in new Hdf5Tree(storage, tree).Records()) {
            var id = record.Open();
            id.Skip(4);
            result.Add(_ReadLink(storage, new(storage.Heap(heap).Read(id.Take(7)))));
          }

          break;
        }
      }

    // Where nobody kept the order they were made in, the alphabet has to do.
    return result.OrderBy(static l => l.Order).ThenBy(static l => l.Name, StringComparer.Ordinal);
  }

  private static _Link _ReadLink(Hdf5Storage storage, Hdf5Cursor message) {
    var version = message.Byte();
    if (version != 1)
      throw new NotSupportedException($"An HDF5 link has version {version}.");

    var flags = message.Byte();
    var kind = (flags & 8) != 0 ? message.Byte() : 0;
    var order = (flags & 4) != 0 ? message.Number(8) : 0;
    message.Skip((flags & 0x10) != 0 ? 1 : 0);
    var name = Encoding.UTF8.GetString(message.Take(message.Length(1 << (flags & 3))));
    switch (kind) {
      case 0:
        return new(name, message.Address(storage.SizeOfOffsets), null, null, order);
      case 1:
        return new(name, null, Encoding.UTF8.GetString(message.Take(message.Short())), null, order);
      case 64: {
        var place = new Hdf5Cursor(message.Take(message.Short()).ToArray());
        place.Skip(1);
        var file = place.Name();
        return new(name, null, place.Name(), file, order);
      }
      default:
        return new(name, null, null, null, order);
    }
  }
}
