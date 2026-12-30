using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.NetCdf;

/// <summary>Reads classic netCDF files: CDF-1, CDF-2 with 64-bit offsets, and CDF-5 with 64-bit sizes.</summary>
public static class NetCdfReader {

  internal const int TagOfDimensions = 10;
  internal const int TagOfVariables = 11;
  internal const int TagOfAttributes = 12;

  private static readonly UTF8Encoding _strictUtf8 = new(false, true);

  /// <summary>Reads a file.</summary>
  public static NetCdfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("netCDF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a file from its bytes.</summary>
  public static NetCdfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a file from its bytes.</summary>
  public static NetCdfFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads what comes before the values. The variables have none then.</summary>
  /// <returns><c>null</c> where the bytes are no netCDF header or only a part of one.</returns>
  internal static NetCdfFile? TryReadHeader(ReadOnlySpan<byte> data) {
    try {
      return IsClassic(data) ? _Read(data, true) : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  internal static bool IsClassic(ReadOnlySpan<byte> data) => data.Length >= 4 && data[..3].SequenceEqual("CDF"u8) && data[3] is 1 or 2 or 5;

  /// <summary>Where a variable lies: what the header states beside the variable itself.</summary>
  private readonly record struct _Place(long Begin, bool IsRecord, long SlabSize);

  private static NetCdfFile _Read(ReadOnlySpan<byte> data, bool isHeaderOnly) {
    if (data.Length >= 4 && data[0] == 0x89 && data[1..4].SequenceEqual("HDF"u8))
      throw new InvalidDataException("This is a netCDF-4 file, which is HDF5 inside and read as such; only the classic netCDF formats are read here.");
    if (!IsClassic(data))
      throw new InvalidDataException("A classic netCDF file starts with CDF and a version of 1, 2 or 5.");

    var version = data[3];
    var header = new _Cursor(data, version);
    var stated = header.Records();
    var dimensions = _Dimensions(ref header);
    var attributes = _Attributes(ref header);
    var count = header.List(TagOfVariables, 4 * header.SizeOfCount + 4 + header.SizeOfOffset + 8, "variables");
    var variables = new NetCdfVariable[count];
    var places = new _Place[count];
    var recordSize = 0L;
    var firstRecordVariable = -1;
    for (var i = 0; i < count; ++i) {
      variables[i] = _Variable(ref header, dimensions, isHeaderOnly ? int.MaxValue : data.Length, out places[i]);
      if (!places[i].IsRecord)
        continue;

      if (firstRecordVariable < 0)
        firstRecordVariable = i;

      recordSize += _Padded(places[i].SlabSize);
    }

    // A record variable that is alone is not padded, whatever the size the header states.
    if (firstRecordVariable >= 0 && recordSize == _Padded(places[firstRecordVariable].SlabSize))
      recordSize = places[firstRecordVariable].SlabSize;

    var records = stated ?? _CountRecords(places, recordSize, data.Length);
    for (var i = 0; i < dimensions.Length; ++i)
      if (dimensions[i].IsUnlimited)
        dimensions[i] = dimensions[i] with { Length = records };

    if (!isHeaderOnly)
      _Load(data, header.Position, variables, places, records, recordSize);

    return new() { Version = version, Dimensions = dimensions, Attributes = attributes, Variables = variables };
  }

  private static long _Padded(long size) => size + 3 & ~3L;

  /// <summary>How many records there are where the writer of a stream did not know: as many as are there.</summary>
  private static long _CountRecords(_Place[] places, long recordSize, long length) {
    if (recordSize == 0)
      return 0;

    var end = places.Where(static p => p.IsRecord && p.SlabSize > 0).Max(static p => (Int128)p.Begin + p.SlabSize);
    return end > length ? 0 : (long)((length - end) / recordSize) + 1;
  }

  private static void _Load(ReadOnlySpan<byte> data, int headerSize, NetCdfVariable[] variables, _Place[] places, long records, long recordSize) {
    var total = 0L;
    for (var i = 0; i < variables.Length; ++i) {
      var (begin, isRecord, slab) = places[i];
      var count = isRecord ? records : 1;
      if (slab == 0 || count == 0)
        continue;

      var variable = variables[i];
      if (begin < headerSize)
        throw new InvalidDataException($"The values of {variable.Name} are said to begin at {begin}, inside the header of {headerSize} bytes.");

      // Before anything is made room for: what the header states has to be there.
      var end = begin + (Int128)(count - 1) * (isRecord ? recordSize : 0) + slab;
      if (end > data.Length)
        throw new InvalidDataException($"The values of {variable.Name} end at {end}, and the file has {data.Length} bytes.");

      // Values of two variables cannot share their bytes, so together they are not larger than the file.
      total += slab * count;
      if (total > data.Length)
        throw new InvalidDataException("The values of the variables overlap.");

      var values = new byte[slab * count];
      for (var record = 0L; record < count; ++record)
        data.Slice((int)(begin + record * recordSize), (int)slab).CopyTo(values.AsSpan((int)(record * slab)));

      variables[i] = new() { Name = variable.Name, Type = variable.Type, DimensionIds = variable.DimensionIds, Attributes = variable.Attributes, Data = values };
    }
  }

  private static NetCdfDimension[] _Dimensions(ref _Cursor header) {
    var result = new NetCdfDimension[header.List(TagOfDimensions, 2 * header.SizeOfCount, "dimensions")];
    var hasRecords = false;
    for (var i = 0; i < result.Length; ++i) {
      var name = header.Name();
      var length = header.Count("length");
      if (length == 0 && hasRecords)
        throw new InvalidDataException("A netCDF file has one record dimension, and here is a second.");

      hasRecords |= length == 0;
      result[i] = new(name, length, length == 0);
    }

    return result;
  }

  private static NetCdfAttribute[] _Attributes(ref _Cursor header) {
    var result = new NetCdfAttribute[header.List(TagOfAttributes, 2 * header.SizeOfCount + 4, "attributes")];
    for (var i = 0; i < result.Length; ++i) {
      var name = header.Name();
      var type = header.Type();
      var count = header.Count("number of values");
      if (count > int.MaxValue)
        throw new InvalidDataException($"The attribute {name} is said to have {count} values.");

      result[i] = new(name, type, header.Bytes(count * NetCdfNumbers.SizeOf(type)).ToArray());
    }

    return result;
  }

  private static NetCdfVariable _Variable(ref _Cursor header, NetCdfDimension[] dimensions, int fileSize, out _Place place) {
    var name = header.Name();
    var rank = header.Count("number of dimensions");
    if (rank > header.Remaining / header.SizeOfCount)
      throw new InvalidDataException($"The variable {name} is said to have {rank} dimensions.");

    var ids = new int[rank];
    for (var i = 0; i < ids.Length; ++i) {
      var id = header.Count("dimension");
      if (id >= dimensions.Length)
        throw new InvalidDataException($"The variable {name} has dimension {id}, and there are {dimensions.Length}.");
      if (i > 0 && dimensions[id].IsUnlimited)
        throw new InvalidDataException($"The record dimension has to be the first of the variable {name}.");

      ids[i] = (int)id;
    }

    var attributes = _Attributes(ref header);
    var type = header.Type();

    // The size is stated too, but follows from the dimensions, and is wrong where it does not fit 32 bits.
    header.SkipCount();
    var begin = header.Offset();
    var isRecord = rank > 0 && dimensions[ids[0]].IsUnlimited;
    var size = (long)NetCdfNumbers.SizeOf(type);
    var lengths = ids.Skip(isRecord ? 1 : 0).Select(id => dimensions[id].Length).ToArray();
    if (lengths.Contains(0))
      size = 0;

    foreach (var length in lengths) {
      if (size > 0 && length > fileSize / size)
        throw new InvalidDataException($"The variable {name} is larger than the file.");

      size *= length;
    }

    place = new(begin, isRecord, size);
    return new() { Name = name, Type = type, DimensionIds = ids, Attributes = attributes };
  }

  /// <summary>Goes through the header.</summary>
  private ref struct _Cursor(ReadOnlySpan<byte> data, int version) {

    private readonly ReadOnlySpan<byte> _data = data;

    public int Position { get; private set; } = 4;

    public readonly int Remaining => this._data.Length - this.Position;

    /// <summary>How many bytes a count takes.</summary>
    public readonly int SizeOfCount => version == 5 ? 8 : 4;

    /// <summary>How many bytes a position in the file takes.</summary>
    public readonly int SizeOfOffset => version == 1 ? 4 : 8;

    private ReadOnlySpan<byte> _Take(int size) {
      if (size > this.Remaining)
        throw new InvalidDataException("The netCDF header is cut off.");

      var result = this._data.Slice(this.Position, size);
      this.Position += size;
      return result;
    }

    private int _Int() => BinaryPrimitives.ReadInt32BigEndian(this._Take(4));

    private long _Number(int size) => size == 8 ? BinaryPrimitives.ReadInt64BigEndian(this._Take(8)) : this._Int();

    public long Count(string what) {
      var result = this._Number(this.SizeOfCount);
      return result >= 0 ? result : throw new InvalidDataException($"A netCDF header states a {what} of {result}.");
    }

    public void SkipCount() => this._Take(this.SizeOfCount);

    /// <summary>How many records there are, or <c>null</c> where the writer did not know.</summary>
    public long? Records() {
      var result = this._Number(this.SizeOfCount);
      return result switch {
        >= 0 => result,
        -1 => null,
        _ => throw new InvalidDataException($"A netCDF header states {result} records."),
      };
    }

    public long Offset() {
      var result = this._Number(this.SizeOfOffset);
      return result >= 0 ? result : throw new InvalidDataException($"A netCDF header has values begin at {result}.");
    }

    /// <summary>How many elements the list at this place has, each of which takes some bytes at least.</summary>
    public int List(int tag, int leastSize, string what) {
      var found = this._Int();
      var count = this.Count($"number of {what}");
      if (found != tag && (found != 0 || count != 0))
        throw new InvalidDataException($"The list of {what} should have the tag {tag}, and has {found}.");
      if (count > this.Remaining / leastSize)
        throw new InvalidDataException($"There are said to be {count} {what}, more than the file has room for.");

      return (int)count;
    }

    public NetCdfType Type() {
      var type = this._Int();
      return NetCdfNumbers.IsKnown(type) ? (NetCdfType)type : throw new InvalidDataException($"netCDF has no type {type}.");
    }

    /// <summary>Some bytes, and what fills the last four of them up.</summary>
    public ReadOnlySpan<byte> Bytes(long size) {
      if (size > this.Remaining)
        throw new InvalidDataException("The netCDF header is cut off.");

      var result = this._Take((int)size);
      this._Take((int)(_Padded(size) - size));
      return result;
    }

    public string Name() {
      // Some Fortran programs count the zero behind a name as a part of it; the netCDF library does not see it.
      var bytes = this.Bytes(this.Count("length of a name")).TrimEnd((byte)0);
      try {
        return _strictUtf8.GetString(bytes);
      } catch (DecoderFallbackException) {
        // Names from before UTF-8 was asked for.
        return Encoding.Latin1.GetString(bytes);
      }
    }
  }
}
