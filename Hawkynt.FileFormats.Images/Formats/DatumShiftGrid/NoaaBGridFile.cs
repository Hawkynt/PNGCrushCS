using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A grid of NOAA's NADCON 5, VERTCON 3 and GEOCON (.b): shifts of latitude, longitude or height, or how uncertain they are.</summary>
/// <remarks>Built from GDAL's <c>noaabdataset.cpp</c> (MIT) and NOAA's Technical Report NOS NGS 63; see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatDetectionPriority(900)]
public sealed class NoaaBGridFile :
    IImageFormatReader<NoaaBGridFile>, IImageToRawImage<NoaaBGridFile>,
    IImageFromRawImage<NoaaBGridFile>, IImageFormatWriter<NoaaBGridFile>,
    IImageInfoReader<NoaaBGridFile> {

  /// <summary>The bytes between the lengths around the header's record.</summary>
  private const int _HEADER_CONTENT = 44;
  private const int _MARKER = sizeof(int);
  private const int _HEADER_SIZE = _HEADER_CONTENT + 2 * _MARKER;
  private const string _PREFIX = "NOAA.";
  /// <summary>Heights are stored in tenths of a metre, less this many.</summary>
  private const int _HEIGHT_BASE = 30000;
  private const double _HEIGHT_STEPS = 10;

  static string IImageFormatMetadata<NoaaBGridFile>.PrimaryExtension => ".b";
  static string[] IImageFormatMetadata<NoaaBGridFile>.FileExtensions => [".b"];
  static NoaaBGridFile IImageFormatReader<NoaaBGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<NoaaBGridFile>.ToBytes(NoaaBGridFile file) => ToBytes(file);

  /// <summary>How many meridians the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many parallels the grid has.</summary>
  public int Height { get; init; }

  /// <summary>Latitude of the lowest row in degrees.</summary>
  public double South { get; init; }

  /// <summary>Longitude of the first column in degrees, positive to the east, mostly from 0 to 360.</summary>
  public double West { get; init; }

  /// <summary>Degrees between two rows.</summary>
  public double LatitudeStep { get; init; } = 0.01;

  /// <summary>Degrees between two columns.</summary>
  public double LongitudeStep { get; init; } = 0.01;

  /// <summary>Whether the file is big-endian, as NADCON 5 is, or little-endian, as VERTCON 3 is.</summary>
  public bool IsBigEndian { get; init; } = true;

  /// <summary>How the values are stored.</summary>
  public NoaaBGridKind Kind { get; init; } = NoaaBGridKind.Single;

  /// <summary>The values, highest row first.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Whether a file opens with a header that describes a net on the globe; there is no signature.</summary>
  /// <remarks>Without the usual lengths around the header's record the extension has to decide.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _HEADER_SIZE)
      return null;
    if (_Header(header) is not { } grid)
      return false;

    var (before, after) = (_Int32(header, grid.IsBigEndian), _Int32(header[(_MARKER + _HEADER_CONTENT)..], grid.IsBigEndian));
    return before == after && before is 0 or _HEADER_CONTENT ? true : null;
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static NoaaBGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static NoaaBGridFile FromSpan(ReadOnlySpan<byte> data) {
    var grid = _CheckedHeader(data);
    var record = grid._RecordSize;
    if (data.Length != _HEADER_SIZE + record * grid.Height)
      throw new InvalidDataException($"The header states {grid.Width}x{grid.Height} nodes, which a file of {data.Length} bytes does not hold.");

    var values = new double[grid.Width * grid.Height];
    for (var y = 0; y < grid.Height; ++y)
      grid._ReadRow(data.Slice(_HEADER_SIZE + (int)record * y, (int)record), values.AsSpan((grid.Height - 1 - y) * grid.Width, grid.Width));

    return new() {
      Width = grid.Width, Height = grid.Height, South = grid.South, West = grid.West,
      LatitudeStep = grid.LatitudeStep, LongitudeStep = grid.LongitudeStep, IsBigEndian = grid.IsBigEndian, Kind = grid.Kind, Values = values,
    };
  }

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    NoaaBGridFile grid;
    try {
      grid = _CheckedHeader(header);
    } catch (InvalidDataException) {
      return null;
    }

    var values = new List<double>();
    var record = grid._RecordSize;
    for (long at = _HEADER_SIZE, end = at + record * grid.Height; at < header.Length && at < end; at += record) {
      var row = header[(int)at..];
      var cells = new double[Math.Min(grid.Width, Math.Max((row.Length - _MARKER) / _SizeOf(grid.Kind), 0))];
      grid._ReadRow(row, cells);
      values.AddRange(cells);
    }

    return DatumShiftPicture.Describe(grid.Width, grid.Height, [.. values], 1);
  }

  private static int _SizeOf(NoaaBGridKind kind) => kind is NoaaBGridKind.Int32 or NoaaBGridKind.Single ? 4 : 2;

  private long _RecordSize => (long)this.Width * _SizeOf(this.Kind) + 2 * _MARKER;

  private bool _LiesOnGlobe => DatumShiftPicture.LiesOnGlobe(this.Width, this.Height, this.South, this.West, this.LatitudeStep, this.LongitudeStep);

  private static int _Int32(ReadOnlySpan<byte> data, bool isBigEndian) => isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(data) : BinaryPrimitives.ReadInt32LittleEndian(data);

  private static double _Double(ReadOnlySpan<byte> data, bool isBigEndian) => isBigEndian ? BinaryPrimitives.ReadDoubleBigEndian(data) : BinaryPrimitives.ReadDoubleLittleEndian(data);

  /// <summary>The header in the byte order that puts it on the globe, or <c>null</c> where neither does.</summary>
  private static NoaaBGridFile? _Header(ReadOnlySpan<byte> data) {
    var content = data[_MARKER..];
    foreach (var isBigEndian in (ReadOnlySpan<bool>)[true, false]) {
      var grid = new NoaaBGridFile {
        IsBigEndian = isBigEndian,
        South = _Double(content, isBigEndian),
        West = _Double(content[8..], isBigEndian),
        LatitudeStep = _Double(content[16..], isBigEndian),
        LongitudeStep = _Double(content[24..], isBigEndian),
        Height = _Int32(content[32..], isBigEndian),
        Width = _Int32(content[36..], isBigEndian),
        Kind = (NoaaBGridKind)_Int32(content[40..], isBigEndian),
      };
      if (Enum.IsDefined(grid.Kind) && grid._LiesOnGlobe)
        return grid;
    }

    return null;
  }

  private static NoaaBGridFile _CheckedHeader(ReadOnlySpan<byte> data)
    => data.Length < _HEADER_SIZE ? throw new InvalidDataException("The NOAA grid ends within its header.")
      : _Header(data) ?? throw new InvalidDataException("The header does not place a NOAA grid on the globe.");

  private void _ReadRow(ReadOnlySpan<byte> record, Span<double> values) {
    var size = _SizeOf(this.Kind);
    for (var x = 0; x < values.Length; ++x) {
      var cell = record.Slice(_MARKER + x * size, size);
      values[x] = this.Kind switch {
        NoaaBGridKind.Int32 => _Int32(cell, this.IsBigEndian),
        NoaaBGridKind.Single => this.IsBigEndian ? BinaryPrimitives.ReadSingleBigEndian(cell) : BinaryPrimitives.ReadSingleLittleEndian(cell),
        _ => (this.IsBigEndian ? BinaryPrimitives.ReadInt16BigEndian(cell) : BinaryPrimitives.ReadInt16LittleEndian(cell)) is var number && this.Kind == NoaaBGridKind.Int16
          ? (double)number
          : _Height(number),
      };
    }
  }

  /// <summary>Whether a grid of a kind holds a value without changing it, apart from rounding to single precision.</summary>
  private static bool _Holds(NoaaBGridKind kind, double value) {
    switch (kind) {
      case NoaaBGridKind.Single:
        return !double.IsFinite(value) || float.IsFinite((float)value);
      case NoaaBGridKind.Int32:
        return value is >= int.MinValue and <= int.MaxValue && value == Math.Floor(value);
      case NoaaBGridKind.Int16:
        return value is >= short.MinValue and <= short.MaxValue && value == Math.Floor(value);
      default:
        // Reading the number back must give the very same height.
        var number = _HeightNumber(value);
        return number is >= short.MinValue and <= short.MaxValue && _Height(number) == value;
    }
  }

  private static double _HeightNumber(double height) => Math.Round(height * _HEIGHT_STEPS) - _HEIGHT_BASE;

  private static double _Height(double number) => (number + _HEIGHT_BASE) / _HEIGHT_STEPS;

  /// <summary>Writes a grid.</summary>
  public static byte[] ToBytes(NoaaBGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (!Enum.IsDefined(file.Kind))
      throw new ArgumentException($"A NOAA grid knows no kind {(int)file.Kind} of values.", nameof(file));
    if (!file._LiesOnGlobe)
      throw new ArgumentException("A NOAA grid needs a place on the globe and distances above zero between its nodes.", nameof(file));

    var record = checked((int)file._RecordSize);
    var data = new byte[checked(_HEADER_SIZE + record * file.Height)];
    var header = data.AsSpan(_MARKER);
    file._Mark(data.AsSpan(0, _HEADER_SIZE));
    file._Write(header, file.South);
    file._Write(header[8..], file.West);
    file._Write(header[16..], file.LatitudeStep);
    file._Write(header[24..], file.LongitudeStep);
    file._Write(header[32..], file.Height);
    file._Write(header[36..], file.Width);
    file._Write(header[40..], (int)file.Kind);

    for (var y = 0; y < file.Height; ++y) {
      var row = data.AsSpan(_HEADER_SIZE + record * y, record);
      file._Mark(row);
      file._WriteRow(row[_MARKER..], file.Values.AsSpan((file.Height - 1 - y) * file.Width, file.Width));
    }

    return data;
  }

  /// <summary>Puts the length of a record's content before and behind it, as FORTRAN does.</summary>
  private void _Mark(Span<byte> record) {
    var length = record.Length - 2 * _MARKER;
    this._Write(record, length);
    this._Write(record[^_MARKER..], length);
  }

  private void _Write(Span<byte> target, int value) {
    if (this.IsBigEndian)
      BinaryPrimitives.WriteInt32BigEndian(target, value);
    else
      BinaryPrimitives.WriteInt32LittleEndian(target, value);
  }

  private void _Write(Span<byte> target, double value) {
    if (this.IsBigEndian)
      BinaryPrimitives.WriteDoubleBigEndian(target, value);
    else
      BinaryPrimitives.WriteDoubleLittleEndian(target, value);
  }

  private void _Write(Span<byte> target, short value) {
    if (this.IsBigEndian)
      BinaryPrimitives.WriteInt16BigEndian(target, value);
    else
      BinaryPrimitives.WriteInt16LittleEndian(target, value);
  }

  private void _WriteRow(Span<byte> row, ReadOnlySpan<double> values) {
    var size = _SizeOf(this.Kind);
    for (var x = 0; x < values.Length; ++x) {
      var value = values[x];
      if (!_Holds(this.Kind, value))
        throw new ArgumentException($"{value} does not fit a NOAA grid of the kind {this.Kind}.");

      var cell = row[(x * size)..];
      switch (this.Kind) {
        case NoaaBGridKind.Int32:
          this._Write(cell, (int)value);
          break;
        case NoaaBGridKind.Single:
          this._Write(cell, BitConverter.SingleToInt32Bits((float)value));
          break;
        case NoaaBGridKind.Int16:
          this._Write(cell, (short)value);
          break;
        default:
          this._Write(cell, (short)_HeightNumber(value));
          break;
      }
    }
  }

  private static void _CheckSize(NoaaBGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
  }

  /// <summary>Draws the grid in grey.</summary>
  public static RawImage ToRawImage(NoaaBGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    return DatumShiftPicture.Draw(file.Width, file.Height, file.Values, [
      (_PREFIX + "South", DatumShiftPicture.Text(file.South)), (_PREFIX + "West", DatumShiftPicture.Text(file.West)),
      (_PREFIX + "LatitudeStep", DatumShiftPicture.Text(file.LatitudeStep)), (_PREFIX + "LongitudeStep", DatumShiftPicture.Text(file.LongitudeStep)),
      (_PREFIX + "Kind", file.Kind.ToString()), (_PREFIX + "ByteOrder", file.IsBigEndian ? "big" : "little"),
    ]);
  }

  /// <summary>Makes a grid from a picture's grey samples.</summary>
  public static NoaaBGridFile FromRawImage(RawImage image) {
    var values = Array.ConvertAll(DatumShiftPicture.Take(image), static v => double.IsNaN(v) ? 0 : v);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var step = DatumShiftPicture.DefaultStep(image.Width, image.Height);
    var kind = entries.TryGetValue("Kind", out var name) && Enum.GetValues<NoaaBGridKind>().Where(k => k.ToString() == name).ToArray() is [var stated]
               && values.All(v => _Holds(stated, v))
      ? stated
      : NoaaBGridKind.Single;

    NoaaBGridFile Placed(double south, double west, double latitudeStep, double longitudeStep) => new() {
      Width = image.Width, Height = image.Height, Values = values, Kind = kind,
      IsBigEndian = !entries.TryGetValue("ByteOrder", out var order) || order != "little",
      South = south, West = west, LatitudeStep = latitudeStep, LongitudeStep = longitudeStep,
    };

    var grid = Placed(
      DatumShiftPicture.Number(entries, "South") ?? 0, DatumShiftPicture.Number(entries, "West") ?? 0,
      DatumShiftPicture.Number(entries, "LatitudeStep") ?? step, DatumShiftPicture.Number(entries, "LongitudeStep") ?? step);

    // The place of another picture may take this one beyond the pole.
    return grid._LiesOnGlobe ? grid : Placed(0, 0, step, step);
  }
}
