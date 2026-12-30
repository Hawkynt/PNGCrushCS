using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Procreate;

/// <summary>A pointer from one object of a keyed archive to another one.</summary>
internal readonly record struct PropertyListUid(int Index);

/// <summary>Reads and writes Apple's binary property lists, version <c>bplist00</c>.</summary>
/// <remarks>
/// Values are <see cref="bool"/>, <see cref="long"/>, <see cref="double"/>, <see cref="string"/>, <c>byte[]</c>,
/// <see cref="PropertyListUid"/>, <c>object[]</c> and <c>Dictionary&lt;string, object&gt;</c>; a <see cref="float"/> is
/// written with four bytes.
/// </remarks>
internal static class BinaryPropertyList {

  private const int _TrailerLength = 32;
  private const int _MaximumDepth = 64;

  public static object Read(byte[] data) => new Reader(data).ReadRoot();

  private static ReadOnlySpan<byte> _Magic => "bplist00"u8;

  private sealed class Reader(byte[] data) {

    private readonly Dictionary<int, object> _known = [];
    private readonly HashSet<int> _open = [];
    private long[] _offsets = [];
    private int _referenceSize;
    private int _end;

    /// <summary>How many more members all containers together may have; no two of them share their bytes in an honest list.</summary>
    private int _membersLeft = data.Length;

    public object ReadRoot() {
      if (data.Length < 8 + _TrailerLength || !data.AsSpan().StartsWith(_Magic))
        throw new InvalidDataException(data.AsSpan().StartsWith("<?xml"u8) ? "The property list is XML, only binary ones are read." : "Not a binary property list.");

      var trailer = data.AsSpan(data.Length - _TrailerLength);
      int offsetSize = trailer[6];
      this._referenceSize = trailer[7];
      var count = BinaryPrimitives.ReadUInt64BigEndian(trailer[8..]);
      var top = BinaryPrimitives.ReadUInt64BigEndian(trailer[16..]);
      var table = BinaryPrimitives.ReadUInt64BigEndian(trailer[24..]);
      if (offsetSize is < 1 or > 8 || this._referenceSize is < 1 or > 8)
        throw new InvalidDataException("The property list has impossible sizes in its trailer.");
      if (table is < 8 || table > (ulong)(data.Length - _TrailerLength) || count == 0 || top >= count || count > ((ulong)(data.Length - _TrailerLength) - table) / (ulong)offsetSize)
        throw new InvalidDataException("The table of the property list does not fit into it.");

      this._end = (int)table;
      this._offsets = new long[(int)count];
      for (var i = 0; i < this._offsets.Length; ++i)
        this._offsets[i] = this._Number((int)table + i * offsetSize, offsetSize);

      return this._Object((long)top, 0);
    }

    private long _Number(int at, int size) {
      if (at < 0 || size > data.Length - at)
        throw new InvalidDataException("The property list ends inside a number.");

      ulong value = 0;
      for (var i = 0; i < size; ++i)
        value = value << 8 | data[at + i];
      return unchecked((long)value);
    }

    private object _Object(long index, int depth) {
      if (index < 0 || index >= this._offsets.Length)
        throw new InvalidDataException($"The property list has no object {index}.");
      if (this._known.TryGetValue((int)index, out var known))
        return known;
      if (depth > _MaximumDepth || !this._open.Add((int)index))
        throw new InvalidDataException("The property list is nested without end.");

      var result = this._Parse(this._offsets[(int)index], depth);
      this._open.Remove((int)index);
      return this._known[(int)index] = result;
    }

    private object _Parse(long offset, int depth) {
      if (offset < 8 || offset >= this._end)
        throw new InvalidDataException("An object of the property list lies outside of it.");

      var at = (int)offset;
      var marker = data[at++];
      var low = marker & 15;
      switch (marker >> 4) {
        case 0 when low is 8 or 9: return low == 9;
        case 1 when low <= 4:
          // Sixteen bytes hold an unsigned number of eight.
          return this._Number(low == 4 ? at + 8 : at, Math.Min(1 << low, 8));
        case 2 when low == 2: return (double)BinaryPrimitives.ReadSingleBigEndian(this._Bytes(at, 4));
        case 2 or 3 when low == 3: return BinaryPrimitives.ReadDoubleBigEndian(this._Bytes(at, 8));
        case 8: return new PropertyListUid(checked((int)Math.Min(this._Number(at, low + 1) & long.MaxValue, int.MaxValue)));
      }

      var count = low;
      if (low == 15) {
        var size = this._Bytes(at, 1)[0];
        if (size >> 4 != 1 || (size & 15) > 3)
          throw new InvalidDataException("The property list has an object of unknown length.");

        var stated = this._Number(at + 1, 1 << (size & 15));
        if (stated < 0 || stated > data.Length)
          throw new InvalidDataException("An object of the property list is longer than it.");
        count = (int)stated;
        at += 1 + (1 << (size & 15));
      }

      switch (marker >> 4) {
        case 4: return this._Bytes(at, count).ToArray();
        case 5: return Encoding.Latin1.GetString(this._Bytes(at, count));
        case 6: return Encoding.BigEndianUnicode.GetString(this._Bytes(at, 2L * count));
        case 10: return this._Members(at, count, depth);
        case 13: {
          var members = this._Members(at, 2L * count, depth);
          var result = new Dictionary<string, object>(count);
          for (var i = 0; i < count; ++i)
            result[members[i] as string ?? throw new InvalidDataException("A key of the property list is no text.")] = members[count + i];
          return result;
        }
        default: throw new InvalidDataException($"The property list has an object of unknown kind 0x{marker:X2}.");
      }
    }

    private object[] _Members(int at, long count, int depth) {
      _ = this._Bytes(at, count * this._referenceSize);
      if ((this._membersLeft -= (int)count) < 0)
        throw new InvalidDataException("The containers of the property list overlap.");

      var result = new object[(int)count];
      for (var i = 0; i < result.Length; ++i)
        result[i] = this._Object(this._Number(at + i * this._referenceSize, this._referenceSize), depth + 1);
      return result;
    }

    private ReadOnlySpan<byte> _Bytes(int at, long count)
      => count <= this._end - at ? data.AsSpan(at, (int)count) : throw new InvalidDataException("The property list ends inside an object.");
  }

  public static byte[] Write(object root) {
    var objects = new List<object>();
    var references = new List<int[]>();
    _Collect(root, objects, references);

    using var result = new MemoryStream();
    result.Write(_Magic);
    var referenceSize = _SizeOf(objects.Count);
    var offsets = new long[objects.Count];
    for (var i = 0; i < offsets.Length; ++i) {
      offsets[i] = result.Position;
      _WriteObject(result, objects[i], references[i], referenceSize);
    }

    var table = result.Position;
    var offsetSize = _SizeOf(table);
    foreach (var offset in offsets)
      _WriteNumber(result, offset, offsetSize);

    result.Write(stackalloc byte[6]);
    result.WriteByte((byte)offsetSize);
    result.WriteByte((byte)referenceSize);
    _WriteNumber(result, offsets.Length, 8);
    _WriteNumber(result, 0, 8);
    _WriteNumber(result, table, 8);
    return result.ToArray();
  }

  private static int _Collect(object value, List<object> objects, List<int[]> references) {
    var index = objects.Count;
    objects.Add(value);
    references.Add([]);
    references[index] = value switch {
      object[] members => [.. members.Select(member => _Collect(member, objects, references))],
      Dictionary<string, object> pairs => [
        .. pairs.Keys.Select(key => _Collect(key, objects, references)),
        .. pairs.Values.Select(member => _Collect(member, objects, references))
      ],
      _ => []
    };
    return index;
  }

  private static void _WriteObject(Stream target, object value, int[] references, int referenceSize) {
    switch (value) {
      case bool flag: target.WriteByte((byte)(flag ? 9 : 8)); return;
      case int number: _WriteInteger(target, number); return;
      case long number: _WriteInteger(target, number); return;
      case float number: {
        Span<byte> bytes = stackalloc byte[5];
        bytes[0] = 0x22;
        BinaryPrimitives.WriteSingleBigEndian(bytes[1..], number);
        target.Write(bytes);
        return;
      }
      case double number: {
        Span<byte> bytes = stackalloc byte[9];
        bytes[0] = 0x23;
        BinaryPrimitives.WriteDoubleBigEndian(bytes[1..], number);
        target.Write(bytes);
        return;
      }
      case PropertyListUid uid: {
        var size = _SizeOf(uid.Index);
        target.WriteByte((byte)(0x80 | size - 1));
        _WriteNumber(target, uid.Index, size);
        return;
      }
      case byte[] data:
        _WriteMarker(target, 4, data.Length);
        target.Write(data);
        return;
      case string text when text.All(char.IsAscii):
        _WriteMarker(target, 5, text.Length);
        target.Write(Encoding.ASCII.GetBytes(text));
        return;
      case string text:
        _WriteMarker(target, 6, text.Length);
        target.Write(Encoding.BigEndianUnicode.GetBytes(text));
        return;
      case object[] members: _WriteMarker(target, 10, members.Length); break;
      case Dictionary<string, object> pairs: _WriteMarker(target, 13, pairs.Count); break;
      default: throw new ArgumentException($"A property list has no {value.GetType().Name}.", nameof(value));
    }

    foreach (var reference in references)
      _WriteNumber(target, reference, referenceSize);
  }

  private static void _WriteMarker(Stream target, int kind, int count) {
    target.WriteByte((byte)(kind << 4 | Math.Min(count, 15)));
    if (count >= 15)
      _WriteInteger(target, count);
  }

  private static void _WriteInteger(Stream target, long value) {
    // Only numbers of eight bytes have a sign.
    var power = value switch { < 0 or > uint.MaxValue => 3, > ushort.MaxValue => 2, > byte.MaxValue => 1, _ => 0 };
    target.WriteByte((byte)(0x10 | power));
    _WriteNumber(target, value, 1 << power);
  }

  private static void _WriteNumber(Stream target, long value, int size) {
    for (var shift = (size - 1) * 8; shift >= 0; shift -= 8)
      target.WriteByte((byte)(value >> shift));
  }

  private static int _SizeOf(long value) => value switch { > uint.MaxValue => 8, > ushort.MaxValue => 4, > byte.MaxValue => 2, _ => 1 };
}
