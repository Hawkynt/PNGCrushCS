using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.Nd2;

/// <summary>
/// NIS-Elements' "CLX Lite" variant encoding, used by every metadata chunk of a version 3 ND2 file:
/// records of a type byte, a name length in UTF-16 units (terminator included), the name, the value.
/// A level (type 11) holds an item count, its byte length from the record's start, its items and an
/// offset table of one 64-bit entry per item; type 76 marks a zlib-compressed remainder.
/// </summary>
internal static class Nd2ClxLite {

  internal const byte Bool = 1;
  internal const byte Int32 = 2;
  internal const byte UInt32 = 3;
  internal const byte Int64 = 4;
  internal const byte UInt64 = 5;
  internal const byte Double = 6;
  internal const byte VoidPointer = 7;
  internal const byte String = 8;
  internal const byte ByteArray = 9;
  internal const byte Level = 11;
  internal const byte Compressed = 76;

  /// <summary>The most nested levels followed; deeper input is refused.</summary>
  private const int _MAXIMUM_DEPTH = 64;

  /// <summary>Decodes a chunk into nested dictionaries; numbers become long or double, strings string, byte arrays byte[].</summary>
  public static Dictionary<string, object?> Decode(ReadOnlySpan<byte> data) {
    var at = 0;
    return _Items(data, ref at, int.MaxValue, 0);
  }

  private static Dictionary<string, object?> _Items(ReadOnlySpan<byte> data, ref int at, long count, int depth) {
    if (depth > _MAXIMUM_DEPTH)
      throw new InvalidDataException("ND2 metadata nests too deeply.");

    var output = new Dictionary<string, object?>(StringComparer.Ordinal);
    for (long i = 0; i < count && at < data.Length; ++i) {
      var start = at;
      var type = data[at];
      if (type == Compressed) {
        // The type byte, a zero name length, eight unknown bytes, then a zlib stream of the rest.
        if (data.Length - at < 12)
          throw new InvalidDataException("ND2 compressed metadata is truncated.");
        var inflated = _Inflate(data[(at + 12)..]);
        var inner = 0;
        return _Items(inflated, ref inner, int.MaxValue, depth + 1);
      }

      if (data.Length - at < 2)
        throw new InvalidDataException("ND2 metadata record is truncated.");
      var nameLength = data[at + 1];
      at += 2;
      if (data.Length - at < nameLength * 2)
        throw new InvalidDataException("ND2 metadata name runs past the chunk.");
      var name = Encoding.Unicode.GetString(data.Slice(at, nameLength * 2)).TrimEnd('\0');
      at += nameLength * 2;

      object? value;
      switch (type) {
        case Bool: value = (long)_Take(data, ref at, 1)[0]; break;
        case Int32: value = (long)BinaryPrimitives.ReadInt32LittleEndian(_Take(data, ref at, 4)); break;
        case UInt32: value = (long)BinaryPrimitives.ReadUInt32LittleEndian(_Take(data, ref at, 4)); break;
        case Int64: value = BinaryPrimitives.ReadInt64LittleEndian(_Take(data, ref at, 8)); break;
        case UInt64:
        case VoidPointer: value = (long)BinaryPrimitives.ReadUInt64LittleEndian(_Take(data, ref at, 8)); break;
        case Double: value = BinaryPrimitives.ReadDoubleLittleEndian(_Take(data, ref at, 8)); break;
        case String: {
          var end = at;
          while (end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0))
            end += 2;
          value = Encoding.Unicode.GetString(data[at..Math.Min(end, data.Length)]);
          at = Math.Min(end + 2, data.Length);
          break;
        }
        case ByteArray: {
          var size = BinaryPrimitives.ReadUInt64LittleEndian(_Take(data, ref at, 8));
          if (size > (ulong)(data.Length - at))
            throw new InvalidDataException("ND2 metadata byte array runs past the chunk.");
          value = _Take(data, ref at, (int)size).ToArray();
          break;
        }
        case Level: {
          var items = BinaryPrimitives.ReadUInt32LittleEndian(_Take(data, ref at, 4));
          var length = BinaryPrimitives.ReadUInt64LittleEndian(_Take(data, ref at, 8));
          var end = start + (long)length;
          if (length > (ulong)(data.Length - start) || end < at || end + items * 8L > data.Length)
            throw new InvalidDataException($"ND2 metadata level '{name}' runs past the chunk.");
          var inner = at;
          var body = data[..(int)end];
          value = _Items(body, ref inner, items, depth + 1);
          at = (int)end + (int)items * 8;
          break;
        }
        default:
          throw new InvalidDataException($"ND2 metadata record type {type} is unknown.");
      }

      // Unnamed items are list entries; later ones of the same name are kept under a numbered key.
      var key = name;
      for (var n = 1; output.ContainsKey(key); ++n)
        key = $"{name}#{n}";
      output[key] = value;
    }

    return output;
  }

  private static ReadOnlySpan<byte> _Take(ReadOnlySpan<byte> data, ref int at, int count) {
    if (data.Length - at < count)
      throw new InvalidDataException("ND2 metadata value runs past the chunk.");
    var slice = data.Slice(at, count);
    at += count;
    return slice;
  }

  private static byte[] _Inflate(ReadOnlySpan<byte> data) {
    // Metadata is small; anything beyond 64 MiB is refused rather than inflated.
    const int limit = 64 << 20;
    using var input = new MemoryStream(data.ToArray());
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    using var output = new MemoryStream();
    var buffer = new byte[81920];
    int read;
    try {
      while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0) {
        output.Write(buffer, 0, read);
        if (output.Length > limit)
          throw new InvalidDataException("ND2 compressed metadata inflates beyond 64 MiB.");
      }
    } catch (InvalidDataException) {
      throw;
    } catch (Exception exception) when (exception is IOException) {
      throw new InvalidDataException("ND2 compressed metadata is damaged.", exception);
    }

    return output.ToArray();
  }

  /// <summary>Looks a value up by a path of names, e.g. <c>SLxImageAttributes</c>, <c>uiWidth</c>.</summary>
  public static object? Find(Dictionary<string, object?> root, params string[] path) {
    object? current = root;
    foreach (var name in path)
      if (current is Dictionary<string, object?> level && level.TryGetValue(name, out var next))
        current = next;
      else
        return null;
    return current;
  }

  /// <summary>Builds CLX Lite records.</summary>
  internal sealed class Builder {
    private readonly MemoryStream _stream = new();

    /// <summary>Where each record written so far starts, for a surrounding level's offset table.</summary>
    private readonly List<long> _starts = [];

    public byte[] ToArray() => this._stream.ToArray();

    private void _Name(byte type, string name) {
      this._starts.Add(this._stream.Length);
      this._stream.WriteByte(type);
      this._stream.WriteByte((byte)(name.Length + 1));
      this._stream.Write(Encoding.Unicode.GetBytes(name + "\0"));
    }

    public Builder UInt(string name, uint value) {
      this._Name(UInt32, name);
      Span<byte> bytes = stackalloc byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
      this._stream.Write(bytes);
      return this;
    }

    public Builder Int(string name, int value) {
      this._Name(Int32, name);
      Span<byte> bytes = stackalloc byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
      this._stream.Write(bytes);
      return this;
    }

    public Builder Real(string name, double value) {
      this._Name(Double, name);
      Span<byte> bytes = stackalloc byte[8];
      BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
      this._stream.Write(bytes);
      return this;
    }

    public Builder Text(string name, string value) {
      this._Name(String, name);
      this._stream.Write(Encoding.Unicode.GetBytes(value + "\0"));
      return this;
    }

    /// <summary>A level of the items <paramref name="build"/> adds, with its length and offset table (offsets from the level record's start).</summary>
    public Builder Group(string name, Action<Builder> build) {
      var inner = new Builder();
      build(inner);
      var items = inner.ToArray();
      var header = 2 + (name.Length + 1) * 2 + 12;

      this._Name(Level, name);
      Span<byte> bytes = stackalloc byte[12];
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)inner._starts.Count);
      BinaryPrimitives.WriteUInt64LittleEndian(bytes[4..], (ulong)(header + items.Length));
      this._stream.Write(bytes);
      this._stream.Write(items);
      Span<byte> entry = stackalloc byte[8];
      foreach (var start in inner._starts) {
        BinaryPrimitives.WriteUInt64LittleEndian(entry, (ulong)(header + start));
        this._stream.Write(entry);
      }

      return this;
    }
  }
}
