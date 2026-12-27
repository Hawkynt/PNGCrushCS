using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Codecs.Samples;

namespace FileFormat.TiaSeries;

/// <summary>Reads TIA series files, SeriesVersion 0x0210 and 0x0220.</summary>
public static class TiaSeriesReader {

  public static TiaSeriesFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TIA series file not found.", file.FullName);

    var series = FromSpan(File.ReadAllBytes(file.FullName));
    return EmiBeside(file) is { } emi
      ? new() {
        Version = series.Version, Kind = series.Kind, TagKind = series.TagKind, TotalElements = series.TotalElements,
        Dimensions = series.Dimensions, Elements = series.Elements, EmiObjectInfo = emi,
      }
      : series;
  }

  public static TiaSeriesFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>The <c>ObjectInfo</c> XML of the .emi beside <c>name_1.ser</c>, <c>name.emi</c>, as ncempy finds it.</summary>
  internal static string? EmiBeside(FileInfo file) {
    var stem = Path.GetFileNameWithoutExtension(file.Name);
    var cut = stem.LastIndexOf('_');
    if (cut <= 0 || file.DirectoryName == null)
      return null;

    var emi = Path.Combine(file.DirectoryName, stem[..cut] + ".emi");
    if (!File.Exists(emi))
      return null;

    var bytes = File.ReadAllBytes(emi);
    var start = bytes.AsSpan().IndexOf("<ObjectInfo>"u8);
    var end = bytes.AsSpan().IndexOf("</ObjectInfo>"u8);
    return start >= 0 && end > start ? Encoding.UTF8.GetString(bytes, start, end + "</ObjectInfo>".Length - start) : null;
  }

  public static TiaSeriesFile FromSpan(ReadOnlySpan<byte> data) {
    if (TiaSeriesFile.MatchesSignature(data) != true)
      throw new InvalidDataException("A TIA series file starts with 'II', 0x0197 and version 0x0210 or 0x0220.");
    if (data.Length < 30)
      throw new InvalidDataException("The TIA series header is cut short.");

    var version = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var wide = version >= 0x0220;
    var kind = (TiaElementKind)BinaryPrimitives.ReadInt32LittleEndian(data[6..]);
    var tagKind = (TiaTagKind)BinaryPrimitives.ReadInt32LittleEndian(data[10..]);
    if (!Enum.IsDefined(kind))
      throw new InvalidDataException($"DataTypeID 0x{(int)kind:X} is neither 1-D (0x4120) nor 2-D (0x4122) data.");
    if (!Enum.IsDefined(tagKind))
      throw new InvalidDataException($"TagTypeID 0x{(int)tagKind:X} is neither time (0x4152) nor time and position (0x4142).");

    var total = BinaryPrimitives.ReadInt32LittleEndian(data[14..]);
    var valid = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
    if (total < 1 || valid < 1 || valid > total)
      throw new InvalidDataException($"A series of {total} elements cannot have {valid} written.");

    var at = 22;
    var offsetArray = _Offset(data, ref at, wide);
    var dimensionCount = _Int(data, ref at);
    if (dimensionCount is < 1 or > 16)
      throw new InvalidDataException($"A series has 1 to 16 scan dimensions, not {dimensionCount}.");

    var dimensions = new List<TiaDimension>(dimensionCount);
    for (var d = 0; d < dimensionCount; ++d) {
      var size = _Int(data, ref at);
      var calibration = new TiaCalibration(_Double(data, ref at), _Double(data, ref at), _Int(data, ref at));
      var description = _Text(data, ref at);
      var units = _Text(data, ref at);
      dimensions.Add(new(size, calibration, description, units));
    }

    var offsetSize = wide ? 8 : 4;
    if (offsetArray < 0 || offsetArray + 2L * total * offsetSize > data.Length)
      throw new InvalidDataException($"The offset arrays of {total} elements at {offsetArray} run past the end of the file.");

    var elements = new List<TiaElement>(valid);
    TiaDataType? common = null;
    for (var k = 0; k < valid; ++k) {
      var dataAt = (int)offsetArray + k * offsetSize;
      var tagAt = (int)offsetArray + (total + k) * offsetSize;
      var element = _Element(data, _Offset(data, ref dataAt, wide), kind);
      if (common is { } type && type != element.DataType)
        throw new InvalidDataException($"Element {k} holds {element.DataType} numbers, the first {type}; this package reads series of one type.");

      common = element.DataType;
      elements.Add(element with { Tag = _Tag(data, _Offset(data, ref tagAt, wide), tagKind) });
    }

    return new() { Version = version, Kind = kind, TagKind = tagKind, TotalElements = total, Dimensions = dimensions, Elements = elements };
  }

  private static TiaElement _Element(ReadOnlySpan<byte> data, long offset, TiaElementKind kind) {
    var header = kind == TiaElementKind.Image ? 50 : 26;
    if (offset < 0 || offset > data.Length - header)
      throw new InvalidDataException($"An element at {offset} lies outside the file.");

    var at = (int)offset;
    var x = new TiaCalibration(_Double(data, ref at), _Double(data, ref at), _Int(data, ref at));
    TiaCalibration? y = kind == TiaElementKind.Image ? new TiaCalibration(_Double(data, ref at), _Double(data, ref at), _Int(data, ref at)) : null;
    var type = (TiaDataType)BinaryPrimitives.ReadInt16LittleEndian(data[at..]);
    at += 2;
    if (!Enum.IsDefined(type))
      throw new InvalidDataException($"DataType {(short)type} is not a TIA data type.");

    var width = _Int(data, ref at);
    var height = kind == TiaElementKind.Image ? _Int(data, ref at) : 1;
    if (width < 1 || height < 1)
      throw new InvalidDataException($"An element needs at least one value, not {width} x {height}.");

    var bytes = (long)width * height * MeasuredSamples.SizeOf(SampleType(type));
    if (bytes > data.Length - at)
      throw new InvalidDataException($"An element of {width} x {height} {type} needs {bytes} bytes; {data.Length - at} are left.");

    return new(width, height, type, x, y, data.Slice(at, (int)bytes).ToArray(), null);
  }

  /// <summary>The tag: TagTypeID as a 4-byte word (the "2 undocumented bytes" are its upper half), the time, then the position.</summary>
  private static TiaTag? _Tag(ReadOnlySpan<byte> data, long offset, TiaTagKind kind) {
    var size = kind == TiaTagKind.TimeAndPosition ? 24 : 8;
    if (offset <= 0 || offset > data.Length - size)
      return null;

    var at = (int)offset;
    // A tag offset that points at something else, as ncempy finds in some files, gives no tag.
    if (_Int(data, ref at) != (int)kind)
      return null;

    var time = _Int(data, ref at);
    return kind == TiaTagKind.TimeAndPosition ? new(time, _Double(data, ref at), _Double(data, ref at)) : new(time, null, null);
  }

  internal static MeasuredSampleType SampleType(TiaDataType type) => type switch {
    TiaDataType.UInt8 => MeasuredSampleType.Byte,
    TiaDataType.UInt16 => MeasuredSampleType.UInt16,
    TiaDataType.UInt32 => MeasuredSampleType.UInt32,
    TiaDataType.Int8 => MeasuredSampleType.SByte,
    TiaDataType.Int16 => MeasuredSampleType.Int16,
    TiaDataType.Int32 => MeasuredSampleType.Int32,
    TiaDataType.Float32 => MeasuredSampleType.Float32,
    TiaDataType.Float64 => MeasuredSampleType.Float64,
    TiaDataType.Complex8 => MeasuredSampleType.ComplexFloat32,
    TiaDataType.Complex16 => MeasuredSampleType.ComplexFloat64,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  private static void _Need(ReadOnlySpan<byte> data, int at, int count) {
    if (at < 0 || at > data.Length - count)
      throw new InvalidDataException("The TIA series header is cut short.");
  }

  private static int _Int(ReadOnlySpan<byte> data, ref int at) {
    _Need(data, at, 4);
    var value = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
    at += 4;
    return value;
  }

  private static long _Offset(ReadOnlySpan<byte> data, ref int at, bool wide) {
    if (!wide)
      return _Int(data, ref at);

    _Need(data, at, 8);
    var value = BinaryPrimitives.ReadInt64LittleEndian(data[at..]);
    at += 8;
    return value;
  }

  private static double _Double(ReadOnlySpan<byte> data, ref int at) {
    _Need(data, at, 8);
    var value = BinaryPrimitives.ReadDoubleLittleEndian(data[at..]);
    at += 8;
    return value;
  }

  private static string _Text(ReadOnlySpan<byte> data, ref int at) {
    var length = _Int(data, ref at);
    if (length < 0)
      throw new InvalidDataException($"A string of {length} characters is not possible.");

    _Need(data, at, length);
    var text = Encoding.Latin1.GetString(data.Slice(at, length));
    at += length;
    return text;
  }
}
