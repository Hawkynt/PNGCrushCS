using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.TerrainGrid;

/// <summary>Heights in the Binary Terrain format of the Virtual Terrain Project (.bt), versions 1.0 to 1.3.</summary>
/// <remarks>Built from the author's four format descriptions and GDAL's <c>btdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x62, 0x69, 0x6E, 0x74, 0x65, 0x72, 0x72, 0x31, 0x2E])]
public sealed class BinaryTerrainFile :
    IImageFormatReader<BinaryTerrainFile>, IImageToRawImage<BinaryTerrainFile>,
    IImageFromRawImage<BinaryTerrainFile>, IImageFormatWriter<BinaryTerrainFile>,
    IImageInfoReader<BinaryTerrainFile> {

  private const int _HEADER_SIZE = 256;
  private const int _LATEST_VERSION = 3;
  private const string _PREFIX = "BT.";
  private const string _PROJECTION = "prj";

  /// <summary>The number of a point without data.</summary>
  public const int NoDataNumber = -32768;

  private static ReadOnlySpan<byte> _Magic => "binterr1."u8;

  static string IImageFormatMetadata<BinaryTerrainFile>.PrimaryExtension => ".bt";
  static string[] IImageFormatMetadata<BinaryTerrainFile>.FileExtensions => [".bt"];
  static BinaryTerrainFile IImageFormatReader<BinaryTerrainFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static BinaryTerrainFile IImageFormatReader<BinaryTerrainFile>.FromFile(FileInfo file) => FromFile(file);
  static byte[] IImageFormatWriter<BinaryTerrainFile>.ToBytes(BinaryTerrainFile file) => ToBytes(file);
  static void IImageFormatWriter<BinaryTerrainFile>.WriteCompanions(BinaryTerrainFile file, FileInfo target) => WriteCompanions(file, target);

  /// <summary>The digit behind "1." in the version, 0 to 3.</summary>
  public int MinorVersion { get; init; } = _LATEST_VERSION;

  /// <summary>How many columns the grid has, from west to east.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has, from south to north.</summary>
  public int Height { get; init; }

  /// <summary>How the numbers are stored.</summary>
  public BinaryTerrainNumbers NumberType { get; init; }

  /// <summary>0 for degrees, 1 for metres, 2 for international feet, 3 for feet of the U.S. survey; before version 1.3, 1 stands for UTM.</summary>
  public short HorizontalUnits { get; init; } = 1;

  /// <summary>The UTM zone, negative in the southern hemisphere, or 0.</summary>
  public short UtmZone { get; init; }

  /// <summary>The geodetic datum: an EPSG code from 6001, or one of the USGS from -2 to 23. Version 1.0 has none.</summary>
  public short Datum { get; init; } = -2;

  /// <summary>The western boundary.</summary>
  public double Left { get; init; }

  /// <summary>The eastern boundary.</summary>
  public double Right { get; init; }

  /// <summary>The southern boundary.</summary>
  public double Bottom { get; init; }

  /// <summary>The northern boundary.</summary>
  public double Top { get; init; }

  /// <summary>Whether the header refers to a <c>.prj</c> file, which versions from 1.2 can.</summary>
  public bool HasExternalProjection { get; init; }

  /// <summary>Metres in one unit of height, as the header states them; 0, which older files have, stands for 1.</summary>
  public float Scale { get; init; } = 1;

  /// <summary>The unused rest of the header where it is not empty.</summary>
  public byte[] Reserved { get; init; } = [];

  /// <summary>The text of the <c>.prj</c> file, which names the coordinate system, or <c>null</c>.</summary>
  public string? Projection { get; init; }

  /// <summary>The numbers as the file holds them, highest row first, from west to east.</summary>
  public double[] Numbers { get; init; } = [];

  /// <summary>The heights in metres, highest row first, with not-a-number for points without data.</summary>
  public double[] GetHeights() {
    var scale = this.Scale == 0 ? 1d : this.Scale;
    return Array.ConvertAll(this.Numbers, n => n == NoDataNumber ? double.NaN : n * scale);
  }

  /// <summary>Whether a file opens with the identification of one of the four versions.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length <= _Magic.Length ? _Magic.StartsWith(header) ? null : false
      : header.StartsWith(_Magic) && header[_Magic.Length] is >= (byte)'0' and <= (byte)'0' + _LATEST_VERSION;

  /// <summary>Reads a grid and the <c>.prj</c> file the header refers to.</summary>
  public static BinaryTerrainFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Binary terrain file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return _Read(data, false, _Header(data, null).HasExternalProjection ? ArcInfoAsciiGridReader.ReadProjection(file) : null);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static BinaryTerrainFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static BinaryTerrainFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false, null);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the numbers so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true, null);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid._Shown(), 1, DatumShiftPicture.WholeSteps, grid._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static BinaryTerrainFile _Read(ReadOnlySpan<byte> data, bool allowPartial, string? projection) {
    var header = _Header(data, null);
    var (width, height, size) = (header.Width, header.Height, _SizeOf(header.NumberType));
    var cells = data[_HEADER_SIZE..];
    var count = (long)width * height;
    var isWhole = cells.Length / size >= count;
    if (!isWhole && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} points of {size} bytes, more than the {cells.Length} bytes after it hold.");

    var numbers = new double[isWhole ? (int)count : cells.Length / size];
    for (var i = 0; i < numbers.Length; ++i) {
      var cell = cells[(i * size)..];
      // Columns from west to east, each from south to north; the start of a file is only looked through for its range.
      numbers[isWhole ? (height - 1 - i % height) * width + i / height : i] = header.NumberType switch {
        BinaryTerrainNumbers.Int16 => (double)BinaryPrimitives.ReadInt16LittleEndian(cell),
        BinaryTerrainNumbers.Int32 => BinaryPrimitives.ReadInt32LittleEndian(cell),
        _ => BinaryPrimitives.ReadSingleLittleEndian(cell),
      };
    }

    return _Header(data, numbers, projection);
  }

  private static int _SizeOf(BinaryTerrainNumbers type) => type == BinaryTerrainNumbers.Int16 ? sizeof(short) : sizeof(int);

  /// <summary>Where the unused rest of the header starts.</summary>
  private static int _ReservedAt(int minorVersion) => minorVersion switch { 0 => 44, 1 => 60, 2 => 62, _ => 66 };

  private static BinaryTerrainFile _Header(ReadOnlySpan<byte> data, double[]? numbers, string? projection = null) {
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Not a binary terrain file: it does not open with binterr1.0 to binterr1.3.");
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The binary terrain file ends within its header.");

    var version = data[_Magic.Length] - '0';
    var width = BinaryPrimitives.ReadInt32LittleEndian(data[10..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data[14..]);
    if (width < 1 || height < 1)
      throw new InvalidDataException($"The header states {width}x{height} points.");

    // Version 1.0 has the size as four bytes and the flag for fractions at the end.
    var isFirst = version == 0;
    var size = isFirst ? BinaryPrimitives.ReadInt32LittleEndian(data[18..]) : _Int16(data, 18);
    var isFraction = _Int16(data, isFirst ? 42 : 20) != 0;
    var type = (size, isFraction) switch {
      (2, false) => BinaryTerrainNumbers.Int16,
      (4, false) => BinaryTerrainNumbers.Int32,
      (4, true) => BinaryTerrainNumbers.Single,
      _ => throw new InvalidDataException($"The header states {(isFraction ? "fractions" : "whole numbers")} of {size} bytes."),
    };

    double Extent(ReadOnlySpan<byte> header, int index)
      => isFirst ? BinaryPrimitives.ReadSingleLittleEndian(header[(26 + index * sizeof(float))..]) : BinaryPrimitives.ReadDoubleLittleEndian(header[(28 + index * sizeof(double))..]);

    var reserved = data[_ReservedAt(version).._HEADER_SIZE];
    return new() {
      MinorVersion = version, Width = width, Height = height, NumberType = type,
      HorizontalUnits = _Int16(data, 22), UtmZone = _Int16(data, 24), Datum = isFirst ? (short)-2 : _Int16(data, 26),
      Left = Extent(data, 0), Right = Extent(data, 1), Bottom = Extent(data, 2), Top = Extent(data, 3),
      HasExternalProjection = version >= 2 && _Int16(data, 60) != 0,
      Scale = version >= 3 ? BinaryPrimitives.ReadSingleLittleEndian(data[62..]) : 1,
      Reserved = reserved.ContainsAnyExcept((byte)0) ? reserved.ToArray() : [],
      Projection = projection, Numbers = numbers ?? [],
    };
  }

  private static short _Int16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);

  /// <summary>Writes a grid in its version.</summary>
  public static byte[] ToBytes(BinaryTerrainFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var version = file.MinorVersion;
    if (version is < 0 or > _LATEST_VERSION)
      throw new ArgumentException($"There is no version 1.{version} of binary terrain files.", nameof(file));

    var reservedAt = _ReservedAt(version);
    if (file.Reserved.Length > _HEADER_SIZE - reservedAt)
      throw new ArgumentException($"A header of version 1.{version} has {_HEADER_SIZE - reservedAt} unused bytes, not {file.Reserved.Length}.", nameof(file));

    var size = _SizeOf(file.NumberType);
    var data = new byte[checked(_HEADER_SIZE + file.Numbers.Length * size)];
    var header = data.AsSpan(0, _HEADER_SIZE);
    _Magic.CopyTo(header);
    header[_Magic.Length] = (byte)('0' + version);
    BinaryPrimitives.WriteInt32LittleEndian(header[10..], file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(header[14..], file.Height);
    BinaryPrimitives.WriteInt16LittleEndian(header[18..], (short)size);
    BinaryPrimitives.WriteInt16LittleEndian(header[(version == 0 ? 42 : 20)..], file.NumberType == BinaryTerrainNumbers.Single ? (short)1 : (short)0);
    BinaryPrimitives.WriteInt16LittleEndian(header[22..], file.HorizontalUnits);
    BinaryPrimitives.WriteInt16LittleEndian(header[24..], file.UtmZone);

    ReadOnlySpan<double> extents = [file.Left, file.Right, file.Bottom, file.Top];
    for (var i = 0; i < extents.Length; ++i)
      if (version == 0)
        BinaryPrimitives.WriteSingleLittleEndian(header[(26 + i * sizeof(float))..], (float)extents[i]);
      else
        BinaryPrimitives.WriteDoubleLittleEndian(header[(28 + i * sizeof(double))..], extents[i]);

    if (version >= 1)
      BinaryPrimitives.WriteInt16LittleEndian(header[26..], file.Datum);
    if (version >= 2)
      BinaryPrimitives.WriteInt16LittleEndian(header[60..], file.HasExternalProjection || file.Projection != null ? (short)1 : (short)0);
    if (version >= 3)
      BinaryPrimitives.WriteSingleLittleEndian(header[62..], file.Scale);

    file.Reserved.CopyTo(header[reservedAt..]);

    var at = _HEADER_SIZE;
    for (var x = 0; x < file.Width; ++x)
      for (var y = file.Height - 1; y >= 0; --y, at += size) {
        var number = file.Numbers[y * file.Width + x];
        var cell = data.AsSpan(at);
        if (file.NumberType == BinaryTerrainNumbers.Single) {
          var single = (float)number;
          if (float.IsInfinity(single) && double.IsFinite(number))
            throw new ArgumentException($"{number} does not fit a number of single precision.", nameof(file));

          BinaryPrimitives.WriteSingleLittleEndian(cell, single);
          continue;
        }

        var (low, high) = file.NumberType == BinaryTerrainNumbers.Int16 ? (short.MinValue, short.MaxValue) : (int.MinValue, int.MaxValue);
        if (!(number >= low && number <= high) || number != Math.Floor(number))
          throw new ArgumentException($"{number} is no whole number of {size * 8} bits.", nameof(file));

        if (size == sizeof(short))
          BinaryPrimitives.WriteInt16LittleEndian(cell, (short)number);
        else
          BinaryPrimitives.WriteInt32LittleEndian(cell, (int)number);
      }

    return data;
  }

  /// <summary>Writes the coordinate system beside the grid, in a <c>.prj</c> file of the same name.</summary>
  public static void WriteCompanions(BinaryTerrainFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file is { Projection: not null, MinorVersion: >= 2 })
      File.WriteAllText(Path.ChangeExtension(target.FullName, ".prj"), file.Projection, new UTF8Encoding(false));
  }

  private static void _CheckSize(BinaryTerrainFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Numbers.Length)
      throw new ArgumentException($"The grid holds {file.Numbers.Length} numbers for {file.Width}x{file.Height} points.", nameof(file));
  }

  /// <summary>Whether numbers that are grey samples have sixteen bits, which a grid of 32-bit whole numbers stands for.</summary>
  private bool _IsDeep => this.NumberType == BinaryTerrainNumbers.Int32;

  private double[] _Shown() => Array.ConvertAll(this.Numbers, static n => n == NoDataNumber ? double.NaN : n);

  /// <summary>Draws the grid in grey, with points that hold no data transparent.</summary>
  public static RawImage ToRawImage(BinaryTerrainFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    foreach (var (name, number) in new[] {
      (nameof(Left), file.Left), (nameof(Right), file.Right), (nameof(Bottom), file.Bottom), (nameof(Top), file.Top),
      (nameof(HorizontalUnits), file.HorizontalUnits), (nameof(UtmZone), file.UtmZone), (nameof(Datum), file.Datum), (nameof(Scale), file.Scale),
    })
      if (double.IsFinite(number))
        entries.Add((_PREFIX + name, DatumShiftPicture.Text(number)));
    if (file.Projection != null)
      entries.Add((_PREFIX + _PROJECTION, file.Projection));

    return DatumShiftPicture.Draw(file.Width, file.Height, file._Shown(), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples: 16 bits for samples of eight, 32 bits for deeper ones.</summary>
  public static BinaryTerrainFile FromRawImage(RawImage image) {
    var samples = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    short Code(string name, short other) => DatumShiftPicture.Number(entries, name) is >= short.MinValue and <= short.MaxValue and var code ? (short)code : other;

    return new() {
      Width = image.Width, Height = image.Height,
      NumberType = DatumShiftPicture.IsDeep(image) ? BinaryTerrainNumbers.Int32 : BinaryTerrainNumbers.Int16,
      Left = DatumShiftPicture.Number(entries, nameof(Left)) ?? 0, Right = DatumShiftPicture.Number(entries, nameof(Right)) ?? image.Width,
      Bottom = DatumShiftPicture.Number(entries, nameof(Bottom)) ?? 0, Top = DatumShiftPicture.Number(entries, nameof(Top)) ?? image.Height,
      HorizontalUnits = Code(nameof(HorizontalUnits), 1), UtmZone = Code(nameof(UtmZone), 0), Datum = Code(nameof(Datum), -2),
      Scale = DatumShiftPicture.Number(entries, nameof(Scale)) is { } scale && float.IsFinite((float)scale) ? (float)scale : 1,
      Projection = entries.GetValueOrDefault(_PROJECTION),
      Numbers = Array.ConvertAll(samples, static s => double.IsNaN(s) ? NoDataNumber : s),
    };
  }
}
