using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.ExchangeGrid;

/// <summary>A Scaled Integer Gridded DEM (.sigdem): heights as whole numbers with a scale.</summary>
/// <remarks>Built from GDAL's <c>sigdemdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x53, 0x49, 0x47, 0x44, 0x45, 0x4D])]
public sealed class SigdemFile :
    IImageFormatReader<SigdemFile>, IImageToRawImage<SigdemFile>,
    IImageFromRawImage<SigdemFile>, IImageFormatWriter<SigdemFile>,
    IImageInfoReader<SigdemFile> {

  private const int _HEADER_SIZE = 132;
  private const string _PREFIX = "SIGDEM.";
  private const string _PROJECTION = "prj";

  /// <summary>The coordinate system of a grid that knows none; GDAL opens no grid without one.</summary>
  private const string _NO_PROJECTION = "LOCAL_CS[\"Unknown\",UNIT[\"Meter\",1.0]]";

  /// <summary>The number of a cell without data.</summary>
  public const int NoDataNumber = int.MinValue;

  private static ReadOnlySpan<byte> _Magic => "SIGDEM"u8;

  static string IImageFormatMetadata<SigdemFile>.PrimaryExtension => ".sigdem";
  static string[] IImageFormatMetadata<SigdemFile>.FileExtensions => [".sigdem"];
  static SigdemFile IImageFormatReader<SigdemFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static SigdemFile IImageFormatReader<SigdemFile>.FromFile(FileInfo file) => FromFile(file);
  static byte[] IImageFormatWriter<SigdemFile>.ToBytes(SigdemFile file) => ToBytes(file);
  static void IImageFormatWriter<SigdemFile>.WriteCompanions(SigdemFile file, FileInfo target) => WriteCompanions(file, target);

  /// <summary>The version, 1 or 2; both have the same layout.</summary>
  public short Version { get; init; } = 1;

  /// <summary>The EPSG code of the coordinate system, or 0 where <see cref="Projection"/> has it.</summary>
  public int EpsgCode { get; init; }

  /// <summary>The coordinate system as the <c>.prj</c> file beside the grid states it, or <c>null</c>.</summary>
  public string? Projection { get; init; }

  /// <summary>What is added to X where the format's own software stores it as a whole number.</summary>
  public double OffsetX { get; init; }

  /// <summary>The steps in one unit of X.</summary>
  public double ScaleX { get; init; } = 1000;

  /// <summary>What is added to Y where the format's own software stores it as a whole number.</summary>
  public double OffsetY { get; init; }

  /// <summary>The steps in one unit of Y.</summary>
  public double ScaleY { get; init; } = 1000;

  /// <summary>The height of the number 0.</summary>
  public double OffsetZ { get; init; }

  /// <summary>The steps in one unit of height.</summary>
  public double ScaleZ { get; init; } = 1000;

  /// <summary>The western edge.</summary>
  public double MinimumX { get; init; }

  /// <summary>The southern edge.</summary>
  public double MinimumY { get; init; }

  /// <summary>The smallest height, as the header states it.</summary>
  public double MinimumZ { get; init; }

  /// <summary>The eastern edge.</summary>
  public double MaximumX { get; init; }

  /// <summary>The northern edge.</summary>
  public double MaximumY { get; init; }

  /// <summary>The largest height, as the header states it.</summary>
  public double MaximumZ { get; init; }

  /// <summary>How many columns the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has.</summary>
  public int Height { get; init; }

  /// <summary>How wide a cell is on the ground.</summary>
  public double CellWidth { get; init; } = 1;

  /// <summary>How tall a cell is on the ground.</summary>
  public double CellHeight { get; init; } = 1;

  /// <summary>The numbers as stored, highest row first, from west to east.</summary>
  public int[] Numbers { get; init; } = [];

  /// <summary>The heights, highest row first, with not-a-number for cells without data.</summary>
  public double[] GetValues() => _Values(this.Numbers, this.OffsetZ, this.ScaleZ);

  private static double[] _Values(int[] numbers, double offset, double scale) {
    var step = scale == 0 ? 0 : 1 / scale;
    return Array.ConvertAll(numbers, n => n == NoDataNumber ? double.NaN : offset + n * step);
  }

  /// <summary>Makes a grid from heights, highest row first, with not-a-number for cells without data.</summary>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="values">The heights.</param>
  /// <param name="scale">The steps in one unit of height to round them to.</param>
  /// <param name="offset">The height of the number 0.</param>
  public static SigdemFile FromValues(int width, int height, ReadOnlySpan<double> values, double scale = 1000, double offset = 0) {
    if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(offset))
      throw new ArgumentOutOfRangeException(nameof(scale), "The scale has to be positive, and both numbers finite.");

    var numbers = new int[values.Length];
    for (var i = 0; i < numbers.Length; ++i) {
      var number = Math.Round((values[i] - offset) * scale, MidpointRounding.AwayFromZero);
      numbers[i] = double.IsNaN(number) ? NoDataNumber
        : number is > int.MinValue and <= int.MaxValue ? (int)number
        : throw new ArgumentException($"The height {values[i]} does not fit 32 bits at a scale of {scale}.", nameof(values));
    }

    var known = _Values(numbers, offset, scale).Where(static v => !double.IsNaN(v)).DefaultIfEmpty(0).ToArray();
    return new() {
      Width = width, Height = height, MaximumX = width, MaximumY = height, Numbers = numbers,
      OffsetZ = offset, ScaleZ = scale, MinimumZ = known.Min(), MaximumZ = known.Max(),
    };
  }

  /// <summary>Reads a grid and the <c>.prj</c> file that stands for a missing EPSG code.</summary>
  public static SigdemFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SIGDEM file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return _Read(data, false, data.Length >= _HEADER_SIZE && BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(8)) <= 0 ? ArcInfoAsciiGridReader.ReadProjection(file) : null);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static SigdemFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static SigdemFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false, null);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the numbers so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true, null);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid.GetValues(), 1, DatumShiftPicture.WholeSteps, grid._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static SigdemFile _Read(ReadOnlySpan<byte> data, bool allowPartial, string? projection) {
    if (data.Length < _HEADER_SIZE || !data.StartsWith(_Magic))
      throw new InvalidDataException("Not a SIGDEM grid: it does not open with SIGDEM and a whole header.");

    var version = BinaryPrimitives.ReadInt16BigEndian(data[6..]);
    if (version is not (1 or 2))
      throw new InvalidDataException($"SIGDEM version {version} is not known.");

    var (width, height) = (BinaryPrimitives.ReadInt32BigEndian(data[108..]), BinaryPrimitives.ReadInt32BigEndian(data[112..]));
    if (width < 1 || height < 1)
      throw new InvalidDataException($"The header states {width}x{height} cells.");

    var (offsetZ, scaleZ) = (_Double(data, 44), _Double(data, 52));
    if (!double.IsFinite(offsetZ) || !double.IsFinite(scaleZ))
      throw new InvalidDataException("The offset or the scale of the heights is not finite.");

    var count = (long)width * height;
    var present = (data.Length - _HEADER_SIZE) / sizeof(int);
    if (count > present && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} cells, the file holds {present}.");

    // The lowest row comes first. The start of a file is only looked through for its range.
    var numbers = new int[(int)Math.Min(count, present)];
    for (var i = 0; i < numbers.Length; ++i)
      numbers[numbers.Length == count ? (height - 1 - i / width) * width + i % width : i] = BinaryPrimitives.ReadInt32BigEndian(data[(_HEADER_SIZE + i * sizeof(int))..]);

    return new() {
      Version = version, EpsgCode = BinaryPrimitives.ReadInt32BigEndian(data[8..]), Projection = projection,
      OffsetX = _Double(data, 12), ScaleX = _Double(data, 20), OffsetY = _Double(data, 28), ScaleY = _Double(data, 36), OffsetZ = offsetZ, ScaleZ = scaleZ,
      MinimumX = _Double(data, 60), MinimumY = _Double(data, 68), MinimumZ = _Double(data, 76),
      MaximumX = _Double(data, 84), MaximumY = _Double(data, 92), MaximumZ = _Double(data, 100),
      Width = width, Height = height, CellWidth = _Double(data, 116), CellHeight = _Double(data, 124), Numbers = numbers,
    };
  }

  private static double _Double(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadDoubleBigEndian(data[at..]);

  /// <summary>Writes a grid.</summary>
  public static byte[] ToBytes(SigdemFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (file.Version is not (1 or 2))
      throw new ArgumentException($"SIGDEM version {file.Version} is not known.", nameof(file));
    if (!double.IsFinite(file.OffsetZ) || !double.IsFinite(file.ScaleZ))
      throw new ArgumentException("The offset or the scale of the heights is not finite.", nameof(file));

    var data = new byte[checked(_HEADER_SIZE + file.Numbers.Length * sizeof(int))];
    _Magic.CopyTo(data);
    BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(6), file.Version);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), file.EpsgCode);
    ReadOnlySpan<double> numbers = [
      file.OffsetX, file.ScaleX, file.OffsetY, file.ScaleY, file.OffsetZ, file.ScaleZ,
      file.MinimumX, file.MinimumY, file.MinimumZ, file.MaximumX, file.MaximumY, file.MaximumZ,
    ];
    for (var i = 0; i < numbers.Length; ++i)
      BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(12 + i * sizeof(double)), numbers[i]);

    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(108), file.Width);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(112), file.Height);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(116), file.CellWidth);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(124), file.CellHeight);
    for (var i = 0; i < file.Numbers.Length; ++i)
      BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(_HEADER_SIZE + i * sizeof(int)), file.Numbers[(file.Height - 1 - i / file.Width) * file.Width + i % file.Width]);

    return data;
  }

  /// <summary>Writes the coordinate system beside a grid without an EPSG code, in a <c>.prj</c> file of the same name.</summary>
  public static void WriteCompanions(SigdemFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.EpsgCode <= 0)
      File.WriteAllText(Path.ChangeExtension(target.FullName, ".prj"), file.Projection ?? _NO_PROJECTION, new UTF8Encoding(false));
  }

  private static void _CheckSize(SigdemFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Numbers.Length)
      throw new ArgumentException($"The grid holds {file.Numbers.Length} numbers for {file.Width}x{file.Height} cells.", nameof(file));
  }

  /// <summary>Whether heights that are grey samples have sixteen bits, which steps finer than a whole one stand for.</summary>
  private bool _IsDeep => this.ScaleZ > 1;

  /// <summary>Draws the grid in grey, with cells that hold no data transparent.</summary>
  public static RawImage ToRawImage(SigdemFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    foreach (var (name, number) in new[] {
      (nameof(EpsgCode), file.EpsgCode), (nameof(MinimumX), file.MinimumX), (nameof(MinimumY), file.MinimumY), (nameof(MaximumX), file.MaximumX),
      (nameof(MaximumY), file.MaximumY), (nameof(CellWidth), file.CellWidth), (nameof(CellHeight), file.CellHeight),
    })
      if (double.IsFinite(number))
        entries.Add((_PREFIX + name, DatumShiftPicture.Text(number)));
    if (file.Projection != null)
      entries.Add((_PREFIX + _PROJECTION, file.Projection));

    return DatumShiftPicture.Draw(file.Width, file.Height, file.GetValues(), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a grid of whole heights from a picture's grey samples, with half steps between them where they have sixteen bits.</summary>
  public static SigdemFile FromRawImage(RawImage image) {
    var samples = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    double Number(string name, double other) => DatumShiftPicture.Number(entries, name) ?? other;

    var grid = FromValues(image.Width, image.Height, samples, DatumShiftPicture.IsDeep(image) ? 2 : 1);
    var (left, bottom) = (Number(nameof(MinimumX), 0), Number(nameof(MinimumY), 0));
    return new() {
      Width = grid.Width, Height = grid.Height, Numbers = grid.Numbers, ScaleZ = grid.ScaleZ, MinimumZ = grid.MinimumZ, MaximumZ = grid.MaximumZ,
      OffsetX = left, OffsetY = bottom, MinimumX = left, MinimumY = bottom,
      MaximumX = Number(nameof(MaximumX), image.Width), MaximumY = Number(nameof(MaximumY), image.Height),
      CellWidth = Number(nameof(CellWidth), 1), CellHeight = Number(nameof(CellHeight), 1),
      EpsgCode = Number(nameof(EpsgCode), 0) is > 0 and <= int.MaxValue and var code ? (int)code : 0,
      Projection = entries.GetValueOrDefault(_PROJECTION),
    };
  }
}
