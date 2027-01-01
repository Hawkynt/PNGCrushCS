using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A geoid grid of Natural Resources Canada (.byn), or how uncertain one is (.err).</summary>
/// <remarks>Built from NRCan's format description and GDAL's <c>byndataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatDetectionPriority(900)]
public sealed class BynGridFile :
    IImageFormatReader<BynGridFile>, IImageToRawImage<BynGridFile>,
    IImageFromRawImage<BynGridFile>, IImageFormatWriter<BynGridFile>,
    IImageInfoReader<BynGridFile> {

  private const int _HEADER_SIZE = 80;
  private const string _PREFIX = "BYN.";
  private const double _ARC_SECONDS = 3600;

  /// <summary>The factor that holds a sample of 16 bits, which is 1/257 of a whole number.</summary>
  private const double _DEEP_FACTOR = 257;

  /// <summary>The number of a node without data in grids of two bytes.</summary>
  private const int _SHORT_NO_DATA = short.MaxValue;

  /// <summary>The value of a node without data in grids of four bytes.</summary>
  private const double _NO_DATA = 9999;

  static string IImageFormatMetadata<BynGridFile>.PrimaryExtension => ".byn";
  static string[] IImageFormatMetadata<BynGridFile>.FileExtensions => [".byn", ".err"];
  static BynGridFile IImageFormatReader<BynGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<BynGridFile>.ToBytes(BynGridFile file) => ToBytes(file);

  /// <summary>Latitude of the lowest row, in seconds of arc unless <see cref="IsScaled"/>.</summary>
  public int South { get; init; }

  /// <summary>Latitude of the highest row, in seconds of arc unless <see cref="IsScaled"/>.</summary>
  public int North { get; init; }

  /// <summary>Longitude of the first column, positive to the east, in seconds of arc unless <see cref="IsScaled"/>.</summary>
  public int West { get; init; }

  /// <summary>Longitude of the last column, positive to the east, in seconds of arc unless <see cref="IsScaled"/>.</summary>
  public int East { get; init; }

  /// <summary>Distance between two rows, in the unit of the boundaries.</summary>
  public short LatitudeStep { get; init; } = 36;

  /// <summary>Distance between two columns, in the unit of the boundaries.</summary>
  public short LongitudeStep { get; init; } = 36;

  /// <summary>Whether the grid says it covers the globe.</summary>
  public bool IsGlobal { get; init; }

  /// <summary>What the values are, 0 to 9; 1 is the distance of ellipsoid and geoid.</summary>
  public short Type { get; init; }

  /// <summary>What a value is multiplied by to be stored.</summary>
  public double Factor { get; init; } = 1000;

  /// <summary>Whether a value takes two bytes instead of four.</summary>
  public bool IsShort { get; init; }

  /// <summary>The height datum, 0 to 4.</summary>
  public short VerticalDatum { get; init; }

  /// <summary>The reference system in which the geoid is static.</summary>
  public short StaticSystem { get; init; }

  /// <summary>The version of <see cref="StaticSystem"/>.</summary>
  public short StaticFrame { get; init; }

  /// <summary>0 for values, 1 for their errors, 2 for velocities, 3 for their errors.</summary>
  public short Data { get; init; }

  /// <summary>What the values are in detail, 0 to 9; the meaning depends on <see cref="Type"/>.</summary>
  public short SubType { get; init; }

  /// <summary>The reference frame, 0 to 2.</summary>
  public short Datum { get; init; }

  /// <summary>The ellipsoid, 0 to 7.</summary>
  public short Ellipsoid { get; init; }

  /// <summary>Whether the values are little-endian; the header always is.</summary>
  public bool IsLittleEndian { get; init; } = true;

  /// <summary>Whether boundaries and distances are scaled by 1000.</summary>
  public bool IsScaled { get; init; }

  /// <summary>The potential of the geoid in m²/s².</summary>
  public double Potential { get; init; }

  /// <summary>The gravitational constant times the mass of the earth in m³/s².</summary>
  public double GravitationalConstant { get; init; }

  /// <summary>0 for tide free, 1 for mean tide, 2 for zero tide.</summary>
  public short TideSystem { get; init; }

  /// <summary>The version of <see cref="Datum"/>.</summary>
  public short Realization { get; init; }

  /// <summary>The epoch as a year.</summary>
  public float Epoch { get; init; }

  /// <summary>0 for values at points, 1 for means.</summary>
  public short PointType { get; init; }

  /// <summary>The last two bytes of the header, zero in new files.</summary>
  public short Spare { get; init; }

  /// <summary>The stored numbers, highest row first: each a value times <see cref="Factor"/>.</summary>
  public int[] Numbers { get; init; } = [];

  /// <summary>How many meridians the grid has.</summary>
  public int Width => _Count(this.West, this.East, this.LongitudeStep);

  /// <summary>How many parallels the grid has.</summary>
  public int Height => _Count(this.South, this.North, this.LatitudeStep);

  /// <summary>The number that stands for a node without data.</summary>
  public double NoDataNumber => this.IsShort ? _SHORT_NO_DATA : _NO_DATA * this.Factor;

  /// <summary>The values, highest row first, with not-a-number for nodes without data.</summary>
  public double[] GetValues() => this._Values(this.Numbers);

  /// <summary>Degrees in one unit of the boundaries and distances.</summary>
  /// <remarks>
  /// A hypothesis for scaled grids, of which none is known. NRCan says "scale is applied (x1000)", which GDAL takes for stored
  /// thousands of seconds. Boundaries too large for that can only be thousandths.
  /// </remarks>
  public double DegreesPerUnit {
    get {
      if (!this.IsScaled)
        return 1 / _ARC_SECONDS;

      var areThousands = this.South >= -324 && this.North <= 324 && this.West >= -1296 && this.East <= 1296;
      return (areThousands ? 1000 : 0.001) / _ARC_SECONDS;
    }
  }

  /// <summary>The nodes between two boundaries, or 0 where that is no number.</summary>
  private static int _Count(int first, int last, short step) {
    if (step < 1 || last < first)
      return 0;

    // Like GDAL, forgive a boundary that was rounded down by one.
    var span = (long)last - first;
    if (step > 1 && span % step == step - 1)
      ++span;

    return (int)Math.Min(span / step + 1, int.MaxValue);
  }

  private int _CellSize => this.IsShort ? sizeof(short) : sizeof(int);

  /// <summary>What is wrong with the header, or <c>null</c>.</summary>
  private string? _Problem() {
    var unit = this.DegreesPerUnit;
    return !DatumShiftPicture.LiesOnGlobe(this.Width, this.Height, this.South * unit, this.West * unit, this.LatitudeStep * unit, this.LongitudeStep * unit) ? "does not place the grid on the globe"
      : this.Type is < 0 or > 9 ? $"states the type {this.Type}"
      : this.VerticalDatum is < 0 or > 4 ? $"states the height datum {this.VerticalDatum}"
      : this.Data is < 0 or > 3 ? $"states the kind of data {this.Data}"
      : this.SubType is < 0 or > 9 ? $"states the sub-type {this.SubType}"
      : this.Datum is < 0 or > 2 ? $"states the reference frame {this.Datum}"
      : this.Ellipsoid is < 0 or > 7 ? $"states the ellipsoid {this.Ellipsoid}"
      : !double.IsFinite(this.Factor) || this.Factor <= 0 || !double.IsFinite(_NO_DATA * this.Factor) ? $"states the factor {this.Factor}"
      : null;
  }

  /// <summary>Whether a file opens with a header that describes a net on the globe; there is no signature.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < _HEADER_SIZE ? null : _Header(header, out _) is { } grid && grid._Problem() == null;

  /// <summary>Reads a grid from bytes.</summary>
  public static BynGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static BynGridFile FromSpan(ReadOnlySpan<byte> data) {
    var grid = _CheckedHeader(data);
    var (width, height) = (grid.Width, grid.Height);
    var cells = data[_HEADER_SIZE..];
    if (cells.Length != (long)width * height * grid._CellSize)
      throw new InvalidDataException($"The header states {width}x{height} nodes of {grid._CellSize} bytes, which the {cells.Length} bytes after it do not match.");

    return _Header(data, out _, grid._ReadNumbers(cells, width * height))!;
  }

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    BynGridFile grid;
    try {
      grid = _CheckedHeader(header);
    } catch (InvalidDataException) {
      return null;
    }

    var (width, height) = (grid.Width, grid.Height);
    var cells = header[_HEADER_SIZE..];
    var count = (int)Math.Min((long)width * height, cells.Length / grid._CellSize);
    return DatumShiftPicture.Describe(width, height, grid._Values(grid._ReadNumbers(cells, count)), 1);
  }

  private static BynGridFile _CheckedHeader(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The BYN grid ends within its header.");

    var grid = _Header(data, out var problem);
    problem ??= grid!._Problem();
    return problem == null ? grid! : throw new InvalidDataException($"The header {problem}, which no BYN grid does.");
  }

  /// <summary>The header, or <c>null</c> where one of its switches is neither on nor off.</summary>
  private static BynGridFile? _Header(ReadOnlySpan<byte> data, out string? problem, int[]? numbers = null) {
    var isGlobal = _Int16(data, 20);
    var cellSize = _Int16(data, 32);
    var byteOrder = _Int16(data, 48);
    var scale = _Int16(data, 50);
    problem = isGlobal is not (0 or 1) ? $"states {isGlobal} for a global grid"
      : cellSize is not (2 or 4) ? $"states values of {cellSize} bytes"
      : byteOrder is not (0 or 1) ? $"states the byte order {byteOrder}"
      : scale is not (0 or 1) ? $"states the scale {scale}"
      : null;
    if (problem != null)
      return null;

    return new() {
      South = BinaryPrimitives.ReadInt32LittleEndian(data),
      North = BinaryPrimitives.ReadInt32LittleEndian(data[4..]),
      West = BinaryPrimitives.ReadInt32LittleEndian(data[8..]),
      East = BinaryPrimitives.ReadInt32LittleEndian(data[12..]),
      LatitudeStep = _Int16(data, 16),
      LongitudeStep = _Int16(data, 18),
      IsGlobal = isGlobal == 1,
      Type = _Int16(data, 22),
      Factor = BinaryPrimitives.ReadDoubleLittleEndian(data[24..]),
      IsShort = cellSize == 2,
      VerticalDatum = _Int16(data, 34),
      StaticSystem = _Int16(data, 36),
      StaticFrame = _Int16(data, 38),
      Data = _Int16(data, 40),
      SubType = _Int16(data, 42),
      Datum = _Int16(data, 44),
      Ellipsoid = _Int16(data, 46),
      IsLittleEndian = byteOrder == 1,
      IsScaled = scale == 1,
      Potential = BinaryPrimitives.ReadDoubleLittleEndian(data[52..]),
      GravitationalConstant = BinaryPrimitives.ReadDoubleLittleEndian(data[60..]),
      TideSystem = _Int16(data, 68),
      Realization = _Int16(data, 70),
      Epoch = BinaryPrimitives.ReadSingleLittleEndian(data[72..]),
      PointType = _Int16(data, 76),
      Spare = _Int16(data, 78),
      Numbers = numbers ?? [],
    };
  }

  private static short _Int16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);

  private int[] _ReadNumbers(ReadOnlySpan<byte> cells, int count) {
    var numbers = new int[count];
    for (var i = 0; i < count; ++i)
      numbers[i] = (this.IsShort, this.IsLittleEndian) switch {
        (true, true) => BinaryPrimitives.ReadInt16LittleEndian(cells[(i * sizeof(short))..]),
        (true, false) => BinaryPrimitives.ReadInt16BigEndian(cells[(i * sizeof(short))..]),
        (false, true) => BinaryPrimitives.ReadInt32LittleEndian(cells[(i * sizeof(int))..]),
        _ => BinaryPrimitives.ReadInt32BigEndian(cells[(i * sizeof(int))..]),
      };

    return numbers;
  }

  private double[] _Values(int[] numbers) {
    var (factor, blank) = (this.Factor, this.NoDataNumber);
    return Array.ConvertAll(numbers, n => n == blank ? double.NaN : n / factor);
  }

  /// <summary>Writes a grid.</summary>
  public static byte[] ToBytes(BynGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file._Problem() is { } problem)
      throw new ArgumentException($"The header {problem}, which no BYN grid does.", nameof(file));

    _CheckSize(file);
    var size = file._CellSize;
    var data = new byte[checked(_HEADER_SIZE + file.Numbers.Length * size)];
    var header = data.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(header, file.South);
    BinaryPrimitives.WriteInt32LittleEndian(header[4..], file.North);
    BinaryPrimitives.WriteInt32LittleEndian(header[8..], file.West);
    BinaryPrimitives.WriteInt32LittleEndian(header[12..], file.East);
    BinaryPrimitives.WriteDoubleLittleEndian(header[24..], file.Factor);
    BinaryPrimitives.WriteDoubleLittleEndian(header[52..], file.Potential);
    BinaryPrimitives.WriteDoubleLittleEndian(header[60..], file.GravitationalConstant);
    BinaryPrimitives.WriteSingleLittleEndian(header[72..], file.Epoch);
    foreach (var (at, number) in (ReadOnlySpan<(int, short)>)[
      (16, file.LatitudeStep), (18, file.LongitudeStep), (20, file.IsGlobal ? (short)1 : (short)0), (22, file.Type), (32, (short)size),
      (34, file.VerticalDatum), (36, file.StaticSystem), (38, file.StaticFrame), (40, file.Data), (42, file.SubType), (44, file.Datum),
      (46, file.Ellipsoid), (48, file.IsLittleEndian ? (short)1 : (short)0), (50, file.IsScaled ? (short)1 : (short)0),
      (68, file.TideSystem), (70, file.Realization), (76, file.PointType), (78, file.Spare),
    ])
      BinaryPrimitives.WriteInt16LittleEndian(header[at..], number);

    for (int i = 0, at = _HEADER_SIZE; i < file.Numbers.Length; ++i, at += size) {
      var number = file.Numbers[i];
      var cell = data.AsSpan(at);
      switch (file.IsShort, file.IsLittleEndian) {
        case (true, _) when number is < short.MinValue or > short.MaxValue:
          throw new ArgumentException($"{number} does not fit a BYN grid of two bytes a value.", nameof(file));
        case (true, true):
          BinaryPrimitives.WriteInt16LittleEndian(cell, (short)number);
          break;
        case (true, false):
          BinaryPrimitives.WriteInt16BigEndian(cell, (short)number);
          break;
        case (false, true):
          BinaryPrimitives.WriteInt32LittleEndian(cell, number);
          break;
        default:
          BinaryPrimitives.WriteInt32BigEndian(cell, number);
          break;
      }
    }

    return data;
  }

  private static void _CheckSize(BynGridFile file) {
    if (file.Numbers.Length == 0 || (long)file.Width * file.Height != file.Numbers.Length)
      throw new ArgumentException($"The grid holds {file.Numbers.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
  }

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(BynGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    return DatumShiftPicture.Draw(file.Width, file.Height, file.GetValues(), file._Fields().Select(static f => (_PREFIX + f.Name, DatumShiftPicture.Text(f.Value))));
  }

  /// <summary>The header's fields by the names of their text entries.</summary>
  private IEnumerable<(string Name, double Value)> _Fields() => [
    (nameof(this.South), this.South), (nameof(this.West), this.West), (nameof(this.LatitudeStep), this.LatitudeStep), (nameof(this.LongitudeStep), this.LongitudeStep),
    (nameof(this.IsScaled), this.IsScaled ? 1 : 0), (nameof(this.IsGlobal), this.IsGlobal ? 1 : 0), (nameof(this.Type), this.Type), (nameof(this.Factor), this.Factor),
    (nameof(this.IsShort), this.IsShort ? 1 : 0), (nameof(this.VerticalDatum), this.VerticalDatum), (nameof(this.StaticSystem), this.StaticSystem),
    (nameof(this.StaticFrame), this.StaticFrame), (nameof(this.Data), this.Data), (nameof(this.SubType), this.SubType), (nameof(this.Datum), this.Datum),
    (nameof(this.Ellipsoid), this.Ellipsoid), (nameof(this.IsLittleEndian), this.IsLittleEndian ? 1 : 0), (nameof(this.Potential), this.Potential),
    (nameof(this.GravitationalConstant), this.GravitationalConstant), (nameof(this.TideSystem), this.TideSystem), (nameof(this.Realization), this.Realization),
    (nameof(this.Epoch), double.Parse(this.Epoch.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)), (nameof(this.PointType), this.PointType),
  ];

  /// <summary>Makes a grid from a picture's grey samples.</summary>
  public static BynGridFile FromRawImage(RawImage image) {
    var values = DatumShiftPicture.Take(image);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    short Short(string name) => DatumShiftPicture.Number(entries, name) is { } number and >= short.MinValue and <= short.MaxValue ? (short)number : (short)0;

    // A place and packing that hold this very picture are kept, anything else gives way to the usual.
    var isScaled = Short(nameof(IsScaled)) == 1;
    var (latitudeStep, longitudeStep) = (Short(nameof(LatitudeStep)), Short(nameof(LongitudeStep)));
    var south = DatumShiftPicture.Number(entries, nameof(South)) ?? double.NaN;
    var west = DatumShiftPicture.Number(entries, nameof(West)) ?? double.NaN;
    var north = south + (image.Height - 1d) * latitudeStep;
    var east = west + (image.Width - 1d) * longitudeStep;
    var isPlaced = latitudeStep > 0 && longitudeStep > 0 && south >= int.MinValue && west >= int.MinValue && north <= int.MaxValue && east <= int.MaxValue;
    if (!isPlaced) {
      var step = Math.Clamp(Math.Min(324000 / Math.Max(image.Height - 1, 1), 1296000 / Math.Max(image.Width - 1, 1)), 1, 36);
      isScaled = false;
      latitudeStep = longitudeStep = (short)step;
      south = west = 0;
      north = Math.Min((image.Height - 1d) * step, int.MaxValue);
      east = Math.Min((image.Width - 1d) * step, int.MaxValue);
    }

    var isShort = Short(nameof(IsShort)) == 1;
    var factor = DatumShiftPicture.Number(entries, nameof(Factor)) ?? 0;
    var numbers = _Pack(values, isShort, factor);
    if (numbers == null) {
      isShort = false;
      factor = values.All(static v => double.IsNaN(v) || v == Math.Floor(v)) ? 1 : _DEEP_FACTOR;
      numbers = _Pack(values, isShort, factor)!;
    }

    var plain = new BynGridFile {
      South = (int)south, North = (int)north, West = (int)west, East = (int)east, LatitudeStep = latitudeStep, LongitudeStep = longitudeStep,
      IsScaled = isScaled, IsShort = isShort, Factor = factor, Numbers = numbers, IsLittleEndian = !entries.ContainsKey(nameof(IsLittleEndian)) || Short(nameof(IsLittleEndian)) == 1,
    };
    if (plain._Problem() is { } problem)
      return isPlaced ? FromRawImage(_WithoutEntries(image)) : throw new ArgumentException($"A picture of {image.Width}x{image.Height} pixels is too large: its header {problem}.", nameof(image));

    var full = new BynGridFile {
      South = plain.South, North = plain.North, West = plain.West, East = plain.East, LatitudeStep = latitudeStep, LongitudeStep = longitudeStep,
      IsScaled = isScaled, IsShort = isShort, Factor = factor, Numbers = numbers, IsLittleEndian = plain.IsLittleEndian,
      IsGlobal = Short(nameof(IsGlobal)) == 1, Type = Short(nameof(Type)), VerticalDatum = Short(nameof(VerticalDatum)),
      StaticSystem = Short(nameof(StaticSystem)), StaticFrame = Short(nameof(StaticFrame)), Data = Short(nameof(Data)), SubType = Short(nameof(SubType)),
      Datum = Short(nameof(Datum)), Ellipsoid = Short(nameof(Ellipsoid)), Potential = DatumShiftPicture.Number(entries, nameof(Potential)) ?? 0,
      GravitationalConstant = DatumShiftPicture.Number(entries, nameof(GravitationalConstant)) ?? 0, TideSystem = Short(nameof(TideSystem)),
      Realization = Short(nameof(Realization)), Epoch = (float)(DatumShiftPicture.Number(entries, nameof(Epoch)) ?? 0), PointType = Short(nameof(PointType)),
    };
    return full._Problem() == null ? full : plain;
  }

  private static RawImage _WithoutEntries(RawImage image) => new() {
    Width = image.Width, Height = image.Height, Format = image.Format, PixelData = image.PixelData,
    Palette = image.Palette, PaletteCount = image.PaletteCount, AlphaTable = image.AlphaTable,
  };

  /// <summary>Stores values with a factor, or gives <c>null</c> where one of them would not read back as itself.</summary>
  private static int[]? _Pack(double[] values, bool isShort, double factor) {
    if (!(factor > 0))
      return null;

    var blank = isShort ? _SHORT_NO_DATA : _NO_DATA * factor;
    if (blank != Math.Floor(blank) || blank > int.MaxValue)
      return null;

    var numbers = new int[values.Length];
    for (var i = 0; i < values.Length; ++i) {
      if (double.IsNaN(values[i])) {
        numbers[i] = (int)blank;
        continue;
      }

      var number = Math.Round(values[i] * factor);
      if (number == blank || number > (isShort ? short.MaxValue : int.MaxValue) || number / factor != values[i])
        return null;

      numbers[i] = (int)number;
    }

    return numbers;
  }
}
