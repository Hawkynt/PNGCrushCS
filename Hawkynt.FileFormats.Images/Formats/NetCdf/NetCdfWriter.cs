using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.NetCdf;

/// <summary>Writes classic netCDF files.</summary>
public static class NetCdfWriter {

  /// <summary>The largest size that fits the header; what is larger is stated as all ones.</summary>
  private const long _LARGEST_STATED_SIZE = 0xFFFFFFFC;

  /// <summary>Writes a file in the version it names, laid out as the netCDF library does it.</summary>
  public static byte[] ToBytes(NetCdfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Version is not (1 or 2 or 5))
      throw new ArgumentException($"There is no classic netCDF version {file.Version}.", nameof(file));
    if (file.Dimensions.Count(static d => d.IsUnlimited) > 1)
      throw new ArgumentException("A netCDF file has one record dimension at most.", nameof(file));
    if (file.Dimensions.FirstOrDefault(static d => d.Length < 0 || d.Length == 0 && !d.IsUnlimited) is { } empty)
      throw new ArgumentException($"The dimension {empty.Name} has a length of {empty.Length}; only the record dimension can be empty.", nameof(file));

    var records = file.Dimensions.FirstOrDefault(static d => d.IsUnlimited)?.Length ?? 0;
    if (file.Version != 5 && file.Dimensions.Any(static d => d.Length > int.MaxValue))
      throw new ArgumentException("A dimension of more than 31 bits needs CDF-5.", nameof(file));

    var variables = file.Variables;
    var isRecord = variables.Select(v => v.DimensionIds is [var first, ..] && file.Dimensions[first].IsUnlimited).ToArray();
    var slabs = variables.Select((v, i) => _SlabSize(file, v, isRecord[i], records)).ToArray();
    var recordSize = slabs.Where((_, i) => isRecord[i]).Sum(_Padded);
    var firstRecord = Array.IndexOf(isRecord, true);

    // A record variable that is alone goes without padding.
    if (firstRecord >= 0 && recordSize == _Padded(slabs[firstRecord]))
      recordSize = slabs[firstRecord];

    // The header is as long wherever the values begin, so it is written once to see how long it is.
    var begins = new long[variables.Count];
    var headerSize = _Header(file, records, slabs, begins).Length;
    var at = (long)headerSize;
    foreach (var pass in new[] { false, true })
      for (var i = 0; i < begins.Length; ++i)
        if (isRecord[i] == pass) {
          begins[i] = at;
          at += _Padded(slabs[i]);
        }

    var recordStart = firstRecord < 0 ? at : begins[firstRecord];
    var size = recordStart + records * recordSize;
    if (size > Array.MaxLength)
      throw new ArgumentException($"The file would have {size} bytes, more than fit an array.", nameof(file));

    var result = new byte[size];
    _Header(file, records, slabs, begins).CopyTo(result, 0);
    for (var i = 0; i < begins.Length; ++i) {
      var count = isRecord[i] ? records : 1;
      var slab = (int)slabs[i];
      for (var record = 0L; record < count; ++record) {
        var target = result.AsSpan((int)(begins[i] + record * recordSize));
        variables[i].Data.AsSpan((int)(record * slab), slab).CopyTo(target);
        if (!isRecord[i] || recordSize != slab)
          _Pad(target[slab..(int)_Padded(slab)], variables[i]);
      }
    }

    return result;
  }

  private static long _Padded(long size) => size + 3 & ~3L;

  /// <summary>Fills up the last four bytes with the variable's fill value.</summary>
  private static void _Pad(Span<byte> gap, NetCdfVariable variable) {
    var size = NetCdfNumbers.SizeOf(variable.Type);
    var fill = variable.Attribute("_FillValue") is { Count: 1 } own && own.Type == variable.Type
      ? own.Data
      : NetCdfNumbers.ToBytes(variable.Type, [NetCdfNumbers.FillValue(variable.Type)]);
    for (; gap.Length >= size; gap = gap[size..])
      fill.CopyTo(gap);
  }

  /// <summary>How many bytes the values take, or those of a record.</summary>
  private static long _SlabSize(NetCdfFile file, NetCdfVariable variable, bool isRecord, long records) {
    if (file.Version != 5 && (NetCdfNumbers.NeedsVersion5(variable.Type) || variable.Attributes.Any(static a => NetCdfNumbers.NeedsVersion5(a.Type))))
      throw new ArgumentException($"The variable {variable.Name} has a type that needs CDF-5.", nameof(file));

    var result = (long)NetCdfNumbers.SizeOf(variable.Type);
    for (var i = isRecord ? 1 : 0; i < variable.DimensionIds.Count; ++i) {
      var dimension = file.Dimensions[variable.DimensionIds[i]];
      if (dimension.IsUnlimited)
        throw new ArgumentException($"The record dimension has to be the first of the variable {variable.Name}.", nameof(file));

      result = checked(result * dimension.Length);
    }

    var expected = isRecord ? checked(result * records) : result;
    if (variable.Data.Length != expected)
      throw new ArgumentException($"The variable {variable.Name} has {variable.Data.Length} bytes of values, and its dimensions ask for {expected}.", nameof(file));

    return result;
  }

  private static byte[] _Header(NetCdfFile file, long records, long[] slabs, long[] begins) {
    using var stream = new MemoryStream();
    var isWide = file.Version == 5;

    void Int(int value) {
      Span<byte> bytes = stackalloc byte[4];
      BinaryPrimitives.WriteInt32BigEndian(bytes, value);
      stream.Write(bytes);
    }

    void Number(long value, bool isLong) {
      if (!isLong) {
        Int((int)value);
        return;
      }

      Span<byte> bytes = stackalloc byte[8];
      BinaryPrimitives.WriteInt64BigEndian(bytes, value);
      stream.Write(bytes);
    }

    void Bytes(ReadOnlySpan<byte> bytes) {
      stream.Write(bytes);
      for (var i = bytes.Length; (i & 3) != 0; ++i)
        stream.WriteByte(0);
    }

    void Name(string name) {
      var bytes = Encoding.UTF8.GetBytes(name);
      Number(bytes.Length, isWide);
      Bytes(bytes);
    }

    void List(int tag, int count) {
      Int(count == 0 ? 0 : tag);
      Number(count, isWide);
    }

    void Attributes(IReadOnlyList<NetCdfAttribute> attributes) {
      List(NetCdfReader.TagOfAttributes, attributes.Count);
      foreach (var attribute in attributes) {
        if (!isWide && NetCdfNumbers.NeedsVersion5(attribute.Type))
          throw new ArgumentException($"The attribute {attribute.Name} has a type that needs CDF-5.", nameof(file));

        Name(attribute.Name);
        Int((int)attribute.Type);
        Number(attribute.Count, isWide);
        Bytes(attribute.Data);
      }
    }

    stream.Write([(byte)'C', (byte)'D', (byte)'F', (byte)file.Version]);
    Number(records, isWide);
    List(NetCdfReader.TagOfDimensions, file.Dimensions.Count);
    foreach (var dimension in file.Dimensions) {
      Name(dimension.Name);
      Number(dimension.IsUnlimited ? 0 : dimension.Length, isWide);
    }

    Attributes(file.Attributes);
    List(NetCdfReader.TagOfVariables, file.Variables.Count);
    for (var i = 0; i < file.Variables.Count; ++i) {
      var variable = file.Variables[i];
      Name(variable.Name);
      Number(variable.DimensionIds.Count, isWide);
      foreach (var id in variable.DimensionIds)
        Number(id, isWide);

      Attributes(variable.Attributes);
      Int((int)variable.Type);
      var size = _Padded(slabs[i]);
      Number(isWide || size <= _LARGEST_STATED_SIZE ? size : -1, isWide);
      Number(begins[i], file.Version != 1);
    }

    return stream.ToArray();
  }
}
