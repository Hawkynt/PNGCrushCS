using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>Reads legacy VTK files of structured points, ASCII or binary, as <c>vtkStructuredPointsReader</c> and <c>vtkDataReader</c> do.</summary>
internal ref struct VtkLegacyReader {

  /// <summary>The first line every legacy file starts with.</summary>
  public static ReadOnlySpan<byte> Magic => "# vtk DataFile Version"u8;

  private readonly ReadOnlySpan<byte> _data;
  private int _at;
  private bool _isBinary;

  private VtkLegacyReader(ReadOnlySpan<byte> data) => this._data = data;

  public static VtkImageFile Read(ReadOnlySpan<byte> data) => new VtkLegacyReader(data)._Read();

  private VtkImageFile _Read() {
    if (!this._data.StartsWith(Magic))
      throw new InvalidDataException("A legacy VTK file starts with \"# vtk DataFile Version\".");

    var version = this._Line()[Magic.Length..].Trim();
    var title = this._Line();
    var type = this._Token() ?? throw _CutOff("the file type");
    this._isBinary = type.Equals("binary", StringComparison.OrdinalIgnoreCase);
    if (!this._isBinary && !type.Equals("ascii", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"A legacy VTK file is ASCII or BINARY, not \"{type}\".");

    if (!string.Equals(this._Token(), "dataset", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException("A legacy VTK file of an image has a DATASET line after the file type.");
    var dataset = this._Token() ?? throw _CutOff("the dataset type");
    if (!dataset.Equals("structured_points", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"This VTK file holds {dataset}, not an image (STRUCTURED_POINTS).");

    int[]? dimensions = null;
    int[]? extent = null;
    double[] spacing = [1, 1, 1], origin = [0, 0, 0];
    var points = new List<VtkDataArray>();
    var cells = new List<VtkDataArray>();
    var tables = new List<VtkLookupTable>();
    List<VtkDataArray>? target = null;
    long count = 0;

    while (this._Token() is { } keyword) {
      switch (keyword.ToLowerInvariant()) {
        case "dimensions":
          dimensions = [this._Int(), this._Int(), this._Int()];
          break;
        case "extent":
          extent = [this._Int(), this._Int(), this._Int(), this._Int(), this._Int(), this._Int()];
          dimensions = [extent[1] - extent[0] + 1, extent[3] - extent[2] + 1, extent[5] - extent[4] + 1];
          break;
        case "spacing" or "aspect_ratio":
          spacing = [this._Double(), this._Double(), this._Double()];
          break;
        case "origin":
          origin = [this._Double(), this._Double(), this._Double()];
          break;
        case "point_data":
          target = points;
          count = this._Long();
          break;
        case "cell_data":
          target = cells;
          count = this._Long();
          break;
        case "field":
          this._Token();
          var arrays = this._Int();
          for (var i = 0; i < arrays; ++i) {
            var name = this._Token() ?? throw _CutOff("a field array");
            if (name.Equals("NULL_ARRAY", StringComparison.Ordinal))
              continue;

            var components = this._Int();
            var tuples = this._Long();
            var array = this._Array(_Decode(name), this._Type(), components, tuples, VtkArrayKind.Field);
            if (target != null)
              target.Add(array);
          }

          break;
        case "scalars": {
          var name = _Decode(this._Token() ?? throw _CutOff("a scalar array"));
          var numberType = this._Type();
          var next = this._Token() ?? throw _CutOff("the scalar array");
          var components = 1;
          if (!next.Equals("lookup_table", StringComparison.OrdinalIgnoreCase)) {
            components = _ParseInt(next);
            next = this._Token() ?? throw _CutOff("the scalar array");
          }

          if (!next.Equals("lookup_table", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A SCALARS array names its LOOKUP_TABLE.");

          var table = this._Token() ?? throw _CutOff("the lookup table name");
          _Into(target).Add(this._Array(name, numberType, components, count, VtkArrayKind.Scalars) with { LookupTable = table });
          break;
        }
        case "color_scalars": {
          var name = _Decode(this._Token() ?? throw _CutOff("a colour array"));
          var components = this._Int();
          if (this._isBinary)
            _Into(target).Add(this._Array(name, VolumeSampleType.UInt8, components, count, VtkArrayKind.ColorScalars));
          else {
            var fractions = this._Array(name, VolumeSampleType.Float32, components, count, VtkArrayKind.ColorScalars);
            var bytes = new byte[fractions.Data.Length / 4];
            for (var i = 0; i < bytes.Length; ++i)
              bytes[i] = (byte)(int)(255.0 * BinaryPrimitives.ReadSingleLittleEndian(fractions.Data.AsSpan(i * 4)) + 0.5);
            _Into(target).Add(fractions with { Type = VolumeSampleType.UInt8, Data = bytes });
          }

          break;
        }
        case "vectors" or "normals":
          _Into(target).Add(this._Array(_Decode(this._Token() ?? throw _CutOff("an array")), this._Type(), 3, count,
            keyword.Equals("vectors", StringComparison.OrdinalIgnoreCase) ? VtkArrayKind.Vectors : VtkArrayKind.Normals));
          break;
        case "texture_coordinates": {
          var name = _Decode(this._Token() ?? throw _CutOff("an array"));
          var components = this._Int();
          _Into(target).Add(this._Array(name, this._Type(), components, count, VtkArrayKind.TextureCoordinates));
          break;
        }
        case "tensors" or "tensors6":
          _Into(target).Add(this._Array(_Decode(this._Token() ?? throw _CutOff("an array")), this._Type(),
            keyword.Equals("tensors6", StringComparison.OrdinalIgnoreCase) ? 6 : 9, count, VtkArrayKind.Tensors));
          break;
        case "global_ids" or "pedigree_ids":
          _Into(target).Add(this._Array(_Decode(this._Token() ?? throw _CutOff("an array")), this._Type(), 1, count,
            keyword.Equals("global_ids", StringComparison.OrdinalIgnoreCase) ? VtkArrayKind.GlobalIds : VtkArrayKind.PedigreeIds));
          break;
        case "lookup_table": {
          var name = this._Token() ?? throw _CutOff("a lookup table");
          var size = this._Int();
          if (size < 0 || size > 1 << 20)
            throw new InvalidDataException($"A lookup table of {size} colours is not believable.");

          var colors = new double[size * 4];
          if (this._isBinary) {
            var bytes = this._Binary(size * 4L);
            for (var i = 0; i < colors.Length; ++i)
              colors[i] = bytes[i] / 255.0;
          } else
            for (var i = 0; i < colors.Length; ++i)
              colors[i] = this._Double();

          tables.Add(new(name, colors));
          break;
        }
        case "metadata":
          this._SkipMetadata();
          break;
        default:
          throw new InvalidDataException($"\"{keyword}\" is no keyword of a legacy VTK image.");
      }
    }

    if (dimensions == null)
      throw new InvalidDataException("The file has no DIMENSIONS.");
    if (dimensions.Any(static d => d < 1))
      throw new InvalidDataException($"DIMENSIONS {string.Join(" ", dimensions)} is no image.");

    var pointCount = (long)dimensions[0] * dimensions[1] * dimensions[2];
    foreach (var array in points)
      if (array.TupleCount < pointCount)
        throw new InvalidDataException($"\"{array.Name}\" has {array.TupleCount} tuples for {pointCount} points.");

    return new() {
      Width = dimensions[0],
      Height = dimensions[1],
      Depth = dimensions[2],
      ExtentStart = extent == null ? [0, 0, 0] : [extent[0], extent[2], extent[4]],
      Spacing = spacing,
      Origin = origin,
      Title = title,
      Version = version,
      PointArrays = points,
      CellArrays = cells,
      LookupTables = tables,
      Encoding = this._isBinary ? VtkEncoding.LegacyBinary : VtkEncoding.LegacyAscii,
    };
  }

  private static List<VtkDataArray> _Into(List<VtkDataArray>? target) => target ?? throw new InvalidDataException("An array comes before POINT_DATA or CELL_DATA says how many tuples it has.");

  private static InvalidDataException _CutOff(string what) => new($"The file ends before {what}.");

  private VolumeSampleType _Type() {
    var name = this._Token() ?? throw _CutOff("a number type");
    return VtkTypes.FromLegacy(name) ?? throw new InvalidDataException($"\"{name}\" is no number type a VTK image can have.");
  }

  /// <summary>Reads an array of <paramref name="tuples"/> tuples: big-endian bytes after the end of the line in a binary file, numbers as text in an ASCII one.</summary>
  private VtkDataArray _Array(string name, VolumeSampleType type, int components, long tuples, VtkArrayKind kind) {
    if (components is < 1 or > 1 << 10 || tuples < 0)
      throw new InvalidDataException($"\"{name}\" has {components} components and {tuples} tuples.");

    var count = tuples * components;
    var bytes = VolumeSamples.BytesFor(type, count);
    if (bytes > int.MaxValue - 64)
      throw new InvalidDataException($"\"{name}\" is larger than this reader holds.");

    byte[] data;
    if (this._isBinary) {
      data = this._Binary(bytes).ToArray();
      if (type != VolumeSampleType.Bit)
        VolumeSamples.Swap(data, type);
    } else {
      // Every number takes two characters at least; fewer left means the array is cut off.
      if (count > (this._data.Length - this._at + 1) / 2)
        throw new InvalidDataException($"\"{name}\" wants {count} numbers, more than the rest of the file holds.");

      data = new byte[bytes];
      for (long i = 0; i < count; ++i)
        VolumeSamples.Write(data, i, type, false, this._Double(), true);
    }

    return new(name, type, components, data, kind);
  }

  /// <summary>Skips to the start of the next line, as <c>vtkReadBinaryData</c> does, then takes the bytes.</summary>
  private ReadOnlySpan<byte> _Binary(long count) {
    var newline = this._data[this._at..].IndexOf((byte)'\n');
    if (newline < 0)
      throw _CutOff("binary data");

    this._at += newline + 1;
    if (count > this._data.Length - this._at)
      throw new InvalidDataException($"{count} bytes of binary data are wanted, and {this._data.Length - this._at} are left.");

    var result = this._data.Slice(this._at, (int)count);
    this._at += (int)count;
    return result;
  }

  /// <summary>Skips a METADATA block, which ends at an empty line.</summary>
  private void _SkipMetadata() {
    this._Line();
    while (this._at < this._data.Length) {
      if (this._Line().Trim().Length == 0)
        return;
    }
  }

  private string _Line() {
    if (this._at >= this._data.Length)
      throw _CutOff("a line of the header");

    var end = this._data[this._at..].IndexOf((byte)'\n');
    var line = end < 0 ? this._data[this._at..] : this._data.Slice(this._at, end);
    this._at = end < 0 ? this._data.Length : this._at + end + 1;
    return Encoding.Latin1.GetString(line).TrimEnd('\r');
  }

  private string? _Token() {
    while (this._at < this._data.Length && _IsSpace(this._data[this._at]))
      ++this._at;
    if (this._at >= this._data.Length)
      return null;

    var start = this._at;
    while (this._at < this._data.Length && !_IsSpace(this._data[this._at]))
      ++this._at;
    if (this._at - start > 255)
      throw new InvalidDataException("A word of the file is longer than VTK reads.");

    return Encoding.Latin1.GetString(this._data[start..this._at]);
  }

  private static bool _IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or (byte)'\v';

  private int _Int() => _ParseInt(this._Token() ?? throw _CutOff("a number"));

  private long _Long() {
    var token = this._Token() ?? throw _CutOff("a number");
    return long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException($"\"{token}\" is no whole number.");
  }

  private static int _ParseInt(string token) => int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException($"\"{token}\" is no whole number.");

  private double _Double() {
    var token = this._Token() ?? throw _CutOff("a number");
    return ParseNumber(token) ?? throw new InvalidDataException($"\"{token}\" is no number.");
  }

  /// <summary>A number as VTK reads it, <c>nan</c> and <c>inf</c> included.</summary>
  public static double? ParseNumber(string token) {
    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
      return value;

    return token.ToLowerInvariant() switch {
      "nan" or "-nan" or "+nan" => double.NaN,
      "inf" or "+inf" or "infinity" or "+infinity" => double.PositiveInfinity,
      "-inf" or "-infinity" => double.NegativeInfinity,
      _ => null,
    };
  }

  /// <summary>Undoes VTK's <c>%XX</c> escapes in names.</summary>
  private static string _Decode(string name) {
    if (!name.Contains('%'))
      return name;

    var result = new StringBuilder();
    for (var i = 0; i < name.Length; ++i)
      if (name[i] == '%' && i <= name.Length - 3 && int.TryParse(name.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) {
        result.Append((char)code);
        i += 2;
      } else
        result.Append(name[i]);

    return result.ToString();
  }
}
