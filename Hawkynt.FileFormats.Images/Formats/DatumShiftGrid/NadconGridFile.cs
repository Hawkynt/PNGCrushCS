using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A grid of NOAA's NADCON (.los, .las), GEOID (.geo) and VERTCON 2 (.94): shifts of longitude, latitude or height, or heights of the geoid.</summary>
/// <remarks>Built from GDAL's <c>loslasdataset.cpp</c> (MIT) and NOAA's own programs; see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class NadconGridFile :
    IImageFormatReader<NadconGridFile>, IImageToRawImage<NadconGridFile>,
    IImageFromRawImage<NadconGridFile>, IImageFormatWriter<NadconGridFile>,
    IImageInfoReader<NadconGridFile> {

  private const int _HEADER_SIZE = 96;
  private const int _TITLE_SIZE = 56;
  private const int _PROGRAM_SIZE = 8;
  private const string _PREFIX = "NADCON.";
  private const string _DEFAULT_TITLE = "NADCON EXTRACTED REGION";
  private const string _DEFAULT_PROGRAM = "NADGRD";

  /// <summary>The fewest columns whose records hold the header.</summary>
  public const int MinimumWidth = _HEADER_SIZE / sizeof(float) - 1;

  /// <summary>The number that stands for a node without data in grids of VERTCON.</summary>
  public const float VertconNoDataValue = 9999;

  static string IImageFormatMetadata<NadconGridFile>.PrimaryExtension => ".los";
  static string[] IImageFormatMetadata<NadconGridFile>.FileExtensions => [".los", ".las", ".geo", ".94"];
  static VideoMode[] IImageFormatMetadata<NadconGridFile>.VideoModes => [new("Default", [(new(MinimumWidth, int.MaxValue), IntegerRange.Any)])];
  static NadconGridFile IImageFormatReader<NadconGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<NadconGridFile>.ToBytes(NadconGridFile file) => ToBytes(file);

  /// <summary>What the grid is called, at most 56 characters.</summary>
  public string Title { get; init; } = _DEFAULT_TITLE;

  /// <summary>The program the grid is for, which tells what its values are: <c>NADGRD</c>, <c>GEOGRD</c> or <c>vertc2.0</c>.</summary>
  public string Program { get; init; } = _DEFAULT_PROGRAM;

  /// <summary>How many meridians the grid has, at least <see cref="MinimumWidth"/>.</summary>
  public int Width { get; init; }

  /// <summary>How many parallels the grid has.</summary>
  public int Height { get; init; }

  /// <summary>Longitude of the first column in degrees, positive to the east.</summary>
  public float West { get; init; }

  /// <summary>Degrees between two columns.</summary>
  public float LongitudeStep { get; init; } = 0.01f;

  /// <summary>Latitude of the lowest row in degrees.</summary>
  public float South { get; init; }

  /// <summary>Degrees between two rows.</summary>
  public float LatitudeStep { get; init; } = 0.01f;

  /// <summary>The angle of the header, 0 in every known file. It is kept and not applied.</summary>
  public float Angle { get; init; }

  /// <summary>What the first record holds behind the header; zeros follow where this is shorter than the record.</summary>
  public byte[] Padding { get; init; } = [];

  /// <summary>The values, highest row first.</summary>
  public float[] Values { get; init; } = [];

  /// <summary>Whether a node of this value holds no data.</summary>
  public bool IsNoData(float value) => float.IsNaN(value) || (_IsVertcon(this.Program) && value == VertconNoDataValue);

  private static bool _IsVertcon(string program) => program.StartsWith("vertc", StringComparison.OrdinalIgnoreCase);

  private static bool _IsKnown(string program) => _IsVertcon(program)
                                                 || program.StartsWith(_DEFAULT_PROGRAM, StringComparison.OrdinalIgnoreCase)
                                                 || program.StartsWith("GEOGRD", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether a file names one of the programs these grids are for.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < _TITLE_SIZE + _PROGRAM_SIZE ? null : _IsKnown(_Text(header.Slice(_TITLE_SIZE, _PROGRAM_SIZE)));

  /// <summary>Reads a grid from bytes.</summary>
  public static NadconGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static NadconGridFile FromSpan(ReadOnlySpan<byte> data) {
    var grid = _Header(data);
    var record = _RecordSize(grid.Width);
    if (data.Length != record * (grid.Height + 1L))
      throw new InvalidDataException($"The header states {grid.Width}x{grid.Height} nodes, which a file of {data.Length} bytes does not hold.");

    var values = new float[grid.Width * grid.Height];
    for (var y = 0; y < grid.Height; ++y)
      _Row(data.Slice((int)record * (y + 1), (int)record), values.AsSpan((grid.Height - 1 - y) * grid.Width, grid.Width));

    return new() {
      Title = grid.Title, Program = grid.Program, Width = grid.Width, Height = grid.Height,
      West = grid.West, LongitudeStep = grid.LongitudeStep, South = grid.South, LatitudeStep = grid.LatitudeStep, Angle = grid.Angle,
      Padding = data[_HEADER_SIZE..(int)record].ToArray(), Values = values,
    };
  }

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    NadconGridFile grid;
    try {
      grid = _Header(header);
    } catch (InvalidDataException) {
      return null;
    }

    var values = new List<float>();
    var record = _RecordSize(grid.Width);
    for (var at = record; at < header.Length && at <= record * grid.Height; at += record) {
      var row = header[(int)at..];
      var cells = new float[Math.Min(grid.Width, Math.Max(row.Length / sizeof(float) - 1, 0))];
      _Row(row, cells);
      values.AddRange(cells);
    }

    return DatumShiftPicture.Describe(grid.Width, grid.Height, grid._Shown([.. values]), 1);
  }

  private static long _RecordSize(int width) => (width + 1L) * sizeof(float);

  private static void _Row(ReadOnlySpan<byte> record, Span<float> values) {
    for (var x = 0; x < values.Length; ++x)
      values[x] = BinaryPrimitives.ReadSingleLittleEndian(record[((x + 1) * sizeof(float))..]);
  }

  private static string _Text(ReadOnlySpan<byte> field) => Encoding.Latin1.GetString(field).TrimEnd(' ');

  private static NadconGridFile _Header(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The NADCON grid ends within its header.");

    var program = _Text(data.Slice(_TITLE_SIZE, _PROGRAM_SIZE));
    if (!_IsKnown(program))
      throw new InvalidDataException("The file names none of the programs NADCON grids are for.");

    var numbers = data[(_TITLE_SIZE + _PROGRAM_SIZE)..];
    var grid = new NadconGridFile {
      Title = _Text(data[.._TITLE_SIZE]),
      Program = program,
      Width = BinaryPrimitives.ReadInt32LittleEndian(numbers),
      Height = BinaryPrimitives.ReadInt32LittleEndian(numbers[4..]),
      West = BinaryPrimitives.ReadSingleLittleEndian(numbers[12..]),
      LongitudeStep = BinaryPrimitives.ReadSingleLittleEndian(numbers[16..]),
      South = BinaryPrimitives.ReadSingleLittleEndian(numbers[20..]),
      LatitudeStep = BinaryPrimitives.ReadSingleLittleEndian(numbers[24..]),
      Angle = BinaryPrimitives.ReadSingleLittleEndian(numbers[28..]),
    };
    if (BinaryPrimitives.ReadInt32LittleEndian(numbers[8..]) is not 1 and var count)
      throw new InvalidDataException($"The header states {count} grids, where a NADCON file holds one.");
    if (grid.Width < MinimumWidth || grid.Height < 1)
      throw new InvalidDataException($"The header states {grid.Width}x{grid.Height} nodes.");
    if (!grid._LiesOnGlobe)
      throw new InvalidDataException("The header does not place a NADCON grid on the globe.");

    return grid;
  }

  private bool _LiesOnGlobe => DatumShiftPicture.LiesOnGlobe(this.Width, this.Height, this.South, this.West, this.LatitudeStep, this.LongitudeStep);

  /// <summary>Writes a grid.</summary>
  public static byte[] ToBytes(NadconGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (file.Width < MinimumWidth)
      throw new ArgumentException($"A NADCON grid has at least {MinimumWidth} columns, this one has {file.Width}.", nameof(file));
    if (!_IsKnown(file.Program))
      throw new ArgumentException($"{file.Program} is none of the programs NADCON grids are for.", nameof(file));
    if (!file._LiesOnGlobe)
      throw new ArgumentException("A NADCON grid needs a place on the globe and distances above zero between its nodes.", nameof(file));

    var record = checked((int)_RecordSize(file.Width));
    if (file.Padding.Length > record - _HEADER_SIZE)
      throw new ArgumentException($"The first record has room for {record - _HEADER_SIZE} bytes behind the header, not for {file.Padding.Length}.", nameof(file));

    var data = new byte[checked(record * (file.Height + 1))];
    _WriteText(file.Title, data.AsSpan(0, _TITLE_SIZE));
    _WriteText(file.Program, data.AsSpan(_TITLE_SIZE, _PROGRAM_SIZE));
    var numbers = data.AsSpan(_TITLE_SIZE + _PROGRAM_SIZE);
    BinaryPrimitives.WriteInt32LittleEndian(numbers, file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(numbers[4..], file.Height);
    BinaryPrimitives.WriteInt32LittleEndian(numbers[8..], 1);
    BinaryPrimitives.WriteSingleLittleEndian(numbers[12..], file.West);
    BinaryPrimitives.WriteSingleLittleEndian(numbers[16..], file.LongitudeStep);
    BinaryPrimitives.WriteSingleLittleEndian(numbers[20..], file.South);
    BinaryPrimitives.WriteSingleLittleEndian(numbers[24..], file.LatitudeStep);
    BinaryPrimitives.WriteSingleLittleEndian(numbers[28..], file.Angle);
    file.Padding.CopyTo(data, _HEADER_SIZE);

    for (var y = 0; y < file.Height; ++y) {
      var row = data.AsSpan(record * (y + 1) + sizeof(float));
      var values = file.Values.AsSpan((file.Height - 1 - y) * file.Width, file.Width);
      for (var x = 0; x < values.Length; ++x)
        BinaryPrimitives.WriteSingleLittleEndian(row[(x * sizeof(float))..], values[x]);
    }

    return data;
  }

  private static bool _Fits(string text, int size) => text.Length <= size && text.All(static c => c <= 0xFF);

  private static void _WriteText(string text, Span<byte> field) {
    if (!_Fits(text, field.Length))
      throw new ArgumentException($"\"{text}\" does not fit {field.Length} characters of Latin-1.", nameof(text));

    field.Fill((byte)' ');
    Encoding.Latin1.GetBytes(text, field);
  }

  private static void _CheckSize(NadconGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
  }

  /// <summary>The values as they are drawn, with not-a-number for nodes without data.</summary>
  private double[] _Shown(float[] values) => Array.ConvertAll(values, v => this.IsNoData(v) ? double.NaN : v);

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(NadconGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    return DatumShiftPicture.Draw(file.Width, file.Height, file._Shown(file.Values), [
      (_PREFIX + "Title", file.Title), (_PREFIX + "Program", file.Program),
      (_PREFIX + "South", DatumShiftPicture.Text(file.South)), (_PREFIX + "West", DatumShiftPicture.Text(file.West)),
      (_PREFIX + "LatitudeStep", DatumShiftPicture.Text(file.LatitudeStep)), (_PREFIX + "LongitudeStep", DatumShiftPicture.Text(file.LongitudeStep)),
    ]);
  }

  /// <summary>Makes a grid from a picture's grey samples.</summary>
  public static NadconGridFile FromRawImage(RawImage image) {
    var values = DatumShiftPicture.Take(image);
    if (image.Width < MinimumWidth)
      throw new ArgumentException($"A NADCON grid needs a picture of at least {MinimumWidth} pixels in width, this one has {image.Width}.", nameof(image));

    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var step = (float)DatumShiftPicture.DefaultStep(image.Width, image.Height);
    var program = entries.TryGetValue("Program", out var named) && _Fits(named, _PROGRAM_SIZE) && _IsKnown(named) ? named : _DEFAULT_PROGRAM;
    var blank = _IsVertcon(program) ? VertconNoDataValue : 0;
    var cells = Array.ConvertAll(values, v => double.IsNaN(v) ? blank : (float)v);
    float Number(string name, float otherwise) => DatumShiftPicture.Number(entries, name) is { } number ? (float)number : otherwise;
    NadconGridFile Placed(float south, float west, float latitudeStep, float longitudeStep) => new() {
      Title = entries.TryGetValue("Title", out var title) && _Fits(title, _TITLE_SIZE) ? title : _DEFAULT_TITLE,
      Program = program, Width = image.Width, Height = image.Height, Values = cells,
      South = south, West = west, LatitudeStep = latitudeStep, LongitudeStep = longitudeStep,
    };

    // The place of another picture may take this one beyond the pole.
    var grid = Placed(Number("South", 0), Number("West", 0), Number("LatitudeStep", step), Number("LongitudeStep", step));
    return grid._LiesOnGlobe ? grid : Placed(0, 0, step, step);
  }
}
