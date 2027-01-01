using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A vertical datum grid of NOAA's VDatum (.gtx): how far two height references lie apart.</summary>
/// <remarks>Built from GDAL's <c>gtxdataset.cpp</c> (MIT) and NOAA's description; see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatDetectionPriority(900)]
public sealed class VdatumGridFile :
    IImageFormatReader<VdatumGridFile>, IImageToRawImage<VdatumGridFile>,
    IImageFromRawImage<VdatumGridFile>, IImageFormatWriter<VdatumGridFile>,
    IImageInfoReader<VdatumGridFile> {

  private const int _HEADER_SIZE = 40;
  private const string _PREFIX = "VDatum.";

  /// <summary>The number that stands for a node without data.</summary>
  public const double NoDataValue = -88.8888;

  /// <summary>More than the rounding of -88.8888 to single precision, less than any file's precision.</summary>
  private const double _NO_DATA_TOLERANCE = 1e-5;

  static string IImageFormatMetadata<VdatumGridFile>.PrimaryExtension => ".gtx";
  static string[] IImageFormatMetadata<VdatumGridFile>.FileExtensions => [".gtx"];
  static VdatumGridFile IImageFormatReader<VdatumGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<VdatumGridFile>.ToBytes(VdatumGridFile file) => ToBytes(file);

  /// <summary>How many meridians the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many parallels the grid has.</summary>
  public int Height { get; init; }

  /// <summary>Latitude of the lowest row in degrees.</summary>
  public double South { get; init; }

  /// <summary>Longitude of the first column in degrees, positive to the east.</summary>
  public double West { get; init; }

  /// <summary>Degrees between two rows.</summary>
  public double LatitudeStep { get; init; } = 0.01;

  /// <summary>Degrees between two columns.</summary>
  public double LongitudeStep { get; init; } = 0.01;

  /// <summary>Whether the file holds doubles, as before October 2009, instead of floats.</summary>
  public bool IsDoublePrecision { get; init; }

  /// <summary>The values, highest row first.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Whether a node of this value holds no data.</summary>
  public static bool IsNoData(double value) => double.IsNaN(value) || Math.Abs(value - NoDataValue) < _NO_DATA_TOLERANCE;

  /// <summary>Whether a file opens with a header that describes a net on the globe; there is no signature.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _HEADER_SIZE)
      return null;

    var grid = _Header(header);
    return _IsAngle(grid.South, 90) && _IsAngle(grid.West, 360)
           && grid.LatitudeStep is >= 1e-6 and <= 90 && grid.LongitudeStep is >= 1e-6 and <= 90
           && grid.Width >= 1 && grid.Height >= 1
           && grid.South + (grid.Height - 1) * grid.LatitudeStep <= 90.01
           && (grid.Width - 1) * grid.LongitudeStep <= 360.01;
  }

  /// <summary>Whether a number is an angle somebody would state, which the tiniest ones next to zero are not.</summary>
  private static bool _IsAngle(double value, double limit) => value == 0 || Math.Abs(value) is var size && size >= 1e-9 && size <= limit;

  /// <summary>Reads a grid from bytes.</summary>
  public static VdatumGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static VdatumGridFile FromSpan(ReadOnlySpan<byte> data) {
    var grid = _CheckedHeader(data);
    var count = (long)grid.Width * grid.Height;
    var cells = data[_HEADER_SIZE..];
    var isDouble = cells.Length == count * sizeof(double);
    if (!isDouble && cells.Length != count * sizeof(float))
      throw new InvalidDataException($"The header states {grid.Width}x{grid.Height} nodes, which the {cells.Length} bytes after it do not match.");

    var values = new double[count];
    for (var y = 0; y < grid.Height; ++y)
      _Values(cells[(y * grid.Width * (isDouble ? sizeof(double) : sizeof(float)))..], isDouble, values.AsSpan((grid.Height - 1 - y) * grid.Width, grid.Width));

    return new() {
      Width = grid.Width, Height = grid.Height, South = grid.South, West = grid.West,
      LatitudeStep = grid.LatitudeStep, LongitudeStep = grid.LongitudeStep, IsDoublePrecision = isDouble, Values = values,
    };
  }

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    VdatumGridFile grid;
    try {
      grid = _CheckedHeader(header);
    } catch (InvalidDataException) {
      return null;
    }

    var count = (long)grid.Width * grid.Height;
    var cells = header[_HEADER_SIZE..];
    var isDouble = cells.Length == count * sizeof(double);
    var values = new double[Math.Min(count, cells.Length / (isDouble ? sizeof(double) : sizeof(float)))];
    _Values(cells, isDouble, values);
    return DatumShiftPicture.Describe(grid.Width, grid.Height, _WithGaps(values), 1);
  }

  private static VdatumGridFile _Header(ReadOnlySpan<byte> data) => new() {
    South = BinaryPrimitives.ReadDoubleBigEndian(data),
    West = BinaryPrimitives.ReadDoubleBigEndian(data[8..]),
    LatitudeStep = BinaryPrimitives.ReadDoubleBigEndian(data[16..]),
    LongitudeStep = BinaryPrimitives.ReadDoubleBigEndian(data[24..]),
    Height = BinaryPrimitives.ReadInt32BigEndian(data[32..]),
    Width = BinaryPrimitives.ReadInt32BigEndian(data[36..]),
  };

  private static VdatumGridFile _CheckedHeader(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The VDatum grid ends within its header.");

    var grid = _Header(data);
    if (grid.Width < 1 || grid.Height < 1)
      throw new InvalidDataException($"The header states {grid.Width}x{grid.Height} nodes.");
    if (!grid._HasPlace)
      throw new InvalidDataException("The header does not place a VDatum grid.");

    return grid;
  }

  private bool _HasPlace => double.IsFinite(this.South) && double.IsFinite(this.West)
                            && double.IsFinite(this.LatitudeStep) && this.LatitudeStep > 0
                            && double.IsFinite(this.LongitudeStep) && this.LongitudeStep > 0;

  private static void _Values(ReadOnlySpan<byte> cells, bool isDouble, Span<double> values) {
    for (var i = 0; i < values.Length; ++i)
      values[i] = isDouble ? BinaryPrimitives.ReadDoubleBigEndian(cells[(i * sizeof(double))..]) : BinaryPrimitives.ReadSingleBigEndian(cells[(i * sizeof(float))..]);
  }

  private static double[] _WithGaps(double[] values) => Array.ConvertAll(values, static v => IsNoData(v) ? double.NaN : v);

  /// <summary>Writes a grid.</summary>
  public static byte[] ToBytes(VdatumGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
    if (!file._HasPlace)
      throw new ArgumentException("A VDatum grid needs a finite place and distances above zero between its nodes.", nameof(file));

    var size = file.IsDoublePrecision ? sizeof(double) : sizeof(float);
    var data = new byte[checked(_HEADER_SIZE + file.Values.Length * size)];
    BinaryPrimitives.WriteDoubleBigEndian(data, file.South);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(8), file.West);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(16), file.LatitudeStep);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(24), file.LongitudeStep);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(32), file.Height);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(36), file.Width);

    var at = _HEADER_SIZE;
    for (var y = file.Height - 1; y >= 0; --y)
      foreach (var value in file.Values.AsSpan(y * file.Width, file.Width)) {
        var number = double.IsNaN(value) ? NoDataValue : value;
        if (file.IsDoublePrecision)
          BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(at), number);
        else if (double.IsFinite(number) && !float.IsFinite((float)number))
          throw new ArgumentException($"{value} does not fit a VDatum grid of single precision.", nameof(file));
        else
          BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(at), (float)number);

        at += size;
      }

    return data;
  }

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(VdatumGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if ((long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));

    return DatumShiftPicture.Draw(file.Width, file.Height, _WithGaps(file.Values), [
      (_PREFIX + "South", DatumShiftPicture.Text(file.South)), (_PREFIX + "West", DatumShiftPicture.Text(file.West)),
      (_PREFIX + "LatitudeStep", DatumShiftPicture.Text(file.LatitudeStep)), (_PREFIX + "LongitudeStep", DatumShiftPicture.Text(file.LongitudeStep)),
    ]);
  }

  /// <summary>Makes a grid from a picture's grey samples.</summary>
  public static VdatumGridFile FromRawImage(RawImage image) {
    var values = DatumShiftPicture.Take(image);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var step = DatumShiftPicture.DefaultStep(image.Width, image.Height);
    double Step(string name) => DatumShiftPicture.Number(entries, name) is { } stated and > 0 ? stated : step;

    return new() {
      Width = image.Width, Height = image.Height, Values = values,
      South = DatumShiftPicture.Number(entries, "South") ?? 0, West = DatumShiftPicture.Number(entries, "West") ?? 0,
      LatitudeStep = Step("LatitudeStep"), LongitudeStep = Step("LongitudeStep"),
    };
  }
}
