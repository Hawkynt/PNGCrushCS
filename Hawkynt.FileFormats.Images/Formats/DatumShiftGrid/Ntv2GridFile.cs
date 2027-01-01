using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A grid shift file of the Canadian National Transformation, version 2 (.gsb): how to get from one datum to another.</summary>
/// <remarks>Built from GDAL's <c>ntv2dataset.cpp</c> (MIT) and Esri's description; see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x4E, 0x55, 0x4D, 0x5F, 0x4F, 0x52, 0x45, 0x43])]
public sealed class Ntv2GridFile :
    IImageFormatReader<Ntv2GridFile>, IImageToRawImage<Ntv2GridFile>,
    IImageFromRawImage<Ntv2GridFile>, IImageFormatWriter<Ntv2GridFile>,
    IImageInfoReader<Ntv2GridFile>, IMultiImageFileFormat<Ntv2GridFile> {

  private const int _RECORD_SIZE = 16;
  private const int _NAME_SIZE = 8;
  private const int _HEADER_RECORDS = 11;
  private const int _HEADER_SIZE = _HEADER_RECORDS * _RECORD_SIZE;
  private const int _NODE_SIZE = Ntv2Grid.BandCount * sizeof(float);
  private const string _PREFIX = "NTv2.";

  private static readonly string[] _BandNames = ["Latitude shift", "Longitude shift, positive to the west", "Latitude accuracy", "Longitude accuracy"];

  static string IImageFormatMetadata<Ntv2GridFile>.PrimaryExtension => ".gsb";
  static string[] IImageFormatMetadata<Ntv2GridFile>.FileExtensions => [".gsb"];
  static FormatCapability IImageFormatMetadata<Ntv2GridFile>.Capabilities => FormatCapability.MultiImage;
  static Ntv2GridFile IImageFormatReader<Ntv2GridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<Ntv2GridFile>.ToBytes(Ntv2GridFile file) => ToBytes(file);

  /// <summary>Whether the numbers of the file are big-endian.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>Whether the datums go by <c>DATUM_F</c> and <c>DATUM_T</c>, as in Canadian files, instead of <c>SYSTEM_F</c> and <c>SYSTEM_T</c>.</summary>
  public bool SaysDatum { get; init; }

  /// <summary>Unit of the angles and shifts: <c>SECONDS</c>, <c>MINUTES</c> or <c>DEGREES</c>.</summary>
  public string Unit { get; init; } = "SECONDS";

  /// <summary>Version of the grids, any text.</summary>
  public string Version { get; init; } = "NTv2.0";

  /// <summary>Name of the datum the shifts start from.</summary>
  public string SystemFrom { get; init; } = "WGS84";

  /// <summary>Name of the datum the shifts lead to.</summary>
  public string SystemTo { get; init; } = "WGS84";

  /// <summary>Semi-major axis of the first datum's ellipsoid in metres.</summary>
  public double MajorAxisFrom { get; init; } = 6378137;

  /// <summary>Semi-minor axis of the first datum's ellipsoid in metres.</summary>
  public double MinorAxisFrom { get; init; } = 6356752.314;

  /// <summary>Semi-major axis of the second datum's ellipsoid in metres.</summary>
  public double MajorAxisTo { get; init; } = 6378137;

  /// <summary>Semi-minor axis of the second datum's ellipsoid in metres.</summary>
  public double MinorAxisTo { get; init; } = 6356752.314;

  /// <summary>The grids in the order of the file.</summary>
  public IReadOnlyList<Ntv2Grid> Grids { get; init; } = [];

  /// <summary>What follows the last grid: as a rule a record named <c>END</c>.</summary>
  public byte[] Trailer { get; init; } = [.. "END     "u8, 0, 0, 0, 0, 0, 0, 0, 0];

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  /// <summary>Takes the records of a header one after another.</summary>
  private ref struct _Records(ReadOnlySpan<byte> data, bool isBigEndian) {
    private ReadOnlySpan<byte> _rest = data;

    /// <summary>The name of the next record without its blanks.</summary>
    public readonly string Name => _Text(this._rest[.._NAME_SIZE]);

    private ReadOnlySpan<byte> _Next(string name) {
      if (this.Name != name)
        throw new InvalidDataException($"The NTv2 file has \"{this.Name}\" where {name} belongs.");

      var value = this._rest[_NAME_SIZE.._RECORD_SIZE];
      this._rest = this._rest[_RECORD_SIZE..];
      return value;
    }

    public string Text(string name) => _Text(this._Next(name));
    public int Count(string name) => this._Next(name) is var value && isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(value) : BinaryPrimitives.ReadInt32LittleEndian(value);
    public double Number(string name) => this._Next(name) is var value && isBigEndian ? BinaryPrimitives.ReadDoubleBigEndian(value) : BinaryPrimitives.ReadDoubleLittleEndian(value);

    private static string _Text(ReadOnlySpan<byte> text) => Encoding.Latin1.GetString(text).TrimEnd(' ');
  }

  /// <summary>Reads a file from bytes.</summary>
  public static Ntv2GridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a file from bytes.</summary>
  public static Ntv2GridFile FromSpan(ReadOnlySpan<byte> data) {
    var overview = _Overview(data, out var count);
    var rest = data[_HEADER_SIZE..];
    var grids = new List<Ntv2Grid>();
    for (var i = 0; i < count; ++i) {
      var header = _GridHeader(rest, overview.IsBigEndian, i);
      var size = (long)header.Width * header.Height * _NODE_SIZE;
      var nodes = rest[_HEADER_SIZE..];
      if (size > nodes.Length)
        throw new InvalidDataException($"Grid {i + 1} of the NTv2 file states {header.Width}x{header.Height} nodes, more than the {nodes.Length} bytes after it hold.");

      grids.Add(_WithBands(header, nodes[..(int)size], overview.IsBigEndian));
      rest = nodes[(int)size..];
    }

    return new() {
      IsBigEndian = overview.IsBigEndian, SaysDatum = overview.SaysDatum, Unit = overview.Unit, Version = overview.Version,
      SystemFrom = overview.SystemFrom, SystemTo = overview.SystemTo,
      MajorAxisFrom = overview.MajorAxisFrom, MinorAxisFrom = overview.MinorAxisFrom, MajorAxisTo = overview.MajorAxisTo, MinorAxisTo = overview.MinorAxisTo,
      Grids = grids, Trailer = rest.ToArray(),
    };
  }

  /// <summary>Reads the size and depth of the first picture; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var overview = _Overview(header, out var count);
      var grid = _GridHeader(header[_HEADER_SIZE..], overview.IsBigEndian, 0);
      var nodes = header[(2 * _HEADER_SIZE)..];
      var values = new double[Math.Min((long)grid.Width * grid.Height, nodes.Length / _NODE_SIZE)];
      for (var i = 0; i < values.Length; ++i)
        values[i] = _Single(nodes[(i * _NODE_SIZE)..], overview.IsBigEndian);

      return DatumShiftPicture.Describe(grid.Width, grid.Height, values, checked(count * Ntv2Grid.BandCount));
    } catch (Exception e) when (e is InvalidDataException or OverflowException) {
      return null;
    }
  }

  private static Ntv2GridFile _Overview(ReadOnlySpan<byte> data, out int count) {
    if (!data.StartsWith("NUM_OREC"u8))
      throw new InvalidDataException("Not an NTv2 file: it does not open with NUM_OREC.");
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The NTv2 file ends within its overview.");
    if (data[24..].StartsWith("NUM_SREC"u8))
      throw new InvalidDataException("The file is a velocity grid with records of 24 bytes, not an NTv2 file.");

    var isBigEndian = BinaryPrimitives.ReadInt32BigEndian(data[_NAME_SIZE..]) == _HEADER_RECORDS;
    var records = new _Records(data[.._HEADER_SIZE], isBigEndian);
    if (records.Count("NUM_OREC") != _HEADER_RECORDS || records.Count("NUM_SREC") != _HEADER_RECORDS)
      throw new InvalidDataException($"The NTv2 file does not state {_HEADER_RECORDS} records for each of its headers.");

    count = records.Count("NUM_FILE");
    if (count < 1)
      throw new InvalidDataException($"The NTv2 file states {count} grids.");

    var unit = records.Text("GS_TYPE");
    var version = records.Text("VERSION");
    var saysDatum = records.Name == "DATUM_F";
    return new() {
      IsBigEndian = isBigEndian, SaysDatum = saysDatum, Unit = unit, Version = version,
      SystemFrom = records.Text(_FromName(saysDatum)), SystemTo = records.Text(_ToName(saysDatum)),
      MajorAxisFrom = records.Number("MAJOR_F"), MinorAxisFrom = records.Number("MINOR_F"),
      MajorAxisTo = records.Number("MAJOR_T"), MinorAxisTo = records.Number("MINOR_T"),
    };
  }

  private static string _FromName(bool saysDatum) => saysDatum ? "DATUM_F" : "SYSTEM_F";
  private static string _ToName(bool saysDatum) => saysDatum ? "DATUM_T" : "SYSTEM_T";

  private static Ntv2Grid _GridHeader(ReadOnlySpan<byte> data, bool isBigEndian, int index) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException($"The NTv2 file ends within the header of grid {index + 1}.");

    var records = new _Records(data[.._HEADER_SIZE], isBigEndian);
    var grid = new Ntv2Grid {
      Name = records.Text("SUB_NAME"), Parent = records.Text("PARENT"), Created = records.Text("CREATED"), Updated = records.Text("UPDATED"),
      South = records.Number("S_LAT"), North = records.Number("N_LAT"), East = records.Number("E_LONG"), West = records.Number("W_LONG"),
      LatitudeStep = records.Number("LAT_INC"), LongitudeStep = records.Number("LONG_INC"),
    };
    var nodes = records.Count("GS_COUNT");
    return nodes > 0 && (long)grid.Width * grid.Height == nodes
      ? grid
      : throw new InvalidDataException($"Grid {index + 1} of the NTv2 file states {nodes} nodes, but its limits make {grid.Width}x{grid.Height}.");
  }

  private static Ntv2Grid _WithBands(Ntv2Grid header, ReadOnlySpan<byte> nodes, bool isBigEndian) {
    var count = nodes.Length / _NODE_SIZE;
    var bands = new float[Ntv2Grid.BandCount][];
    for (var band = 0; band < bands.Length; ++band) {
      bands[band] = new float[count];

      // From the south-east corner westwards and then north: the picture's pixels in reverse.
      for (var i = 0; i < count; ++i)
        bands[band][count - 1 - i] = _Single(nodes[(i * _NODE_SIZE + band * sizeof(float))..], isBigEndian);
    }

    return new() {
      Name = header.Name, Parent = header.Parent, Created = header.Created, Updated = header.Updated,
      South = header.South, North = header.North, East = header.East, West = header.West,
      LatitudeStep = header.LatitudeStep, LongitudeStep = header.LongitudeStep, Bands = bands,
    };
  }

  private static float _Single(ReadOnlySpan<byte> data, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadSingleBigEndian(data) : BinaryPrimitives.ReadSingleLittleEndian(data);

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  /// <summary>Puts records one after another.</summary>
  private ref struct _Output(Span<byte> data, bool isBigEndian) {
    private Span<byte> _rest = data;

    private Span<byte> _Next(int size) {
      var place = this._rest[..size];
      this._rest = this._rest[size..];
      return place;
    }

    private Span<byte> _Record(string name) {
      _Put(name, this._Next(_NAME_SIZE));
      return this._Next(_RECORD_SIZE - _NAME_SIZE);
    }

    public void Text(string name, string value) {
      if (value.Length > _NAME_SIZE || value.Any(static c => c > 255))
        throw new ArgumentException($"{name} holds at most {_NAME_SIZE} Latin letters, not \"{value}\".");

      _Put(value, this._Record(name));
    }

    public void Count(string name, int value) {
      if (isBigEndian)
        BinaryPrimitives.WriteInt32BigEndian(this._Record(name), value);
      else
        BinaryPrimitives.WriteInt32LittleEndian(this._Record(name), value);
    }

    public void Number(string name, double value) {
      if (isBigEndian)
        BinaryPrimitives.WriteDoubleBigEndian(this._Record(name), value);
      else
        BinaryPrimitives.WriteDoubleLittleEndian(this._Record(name), value);
    }

    public void Single(float value) {
      if (isBigEndian)
        BinaryPrimitives.WriteSingleBigEndian(this._Next(sizeof(float)), value);
      else
        BinaryPrimitives.WriteSingleLittleEndian(this._Next(sizeof(float)), value);
    }

    public void Bytes(ReadOnlySpan<byte> value) => value.CopyTo(this._Next(value.Length));

    private static void _Put(string text, Span<byte> place) => Encoding.Latin1.GetBytes(text.PadRight(_NAME_SIZE), place);
  }

  /// <summary>Writes a file.</summary>
  public static byte[] ToBytes(Ntv2GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Grids.Count == 0)
      throw new ArgumentException("An NTv2 file needs at least one grid.", nameof(file));
    if (file.Grids.Select(static g => g.Fault()).FirstOrDefault(static f => f != null) is { } fault)
      throw new ArgumentException(fault, nameof(file));

    var size = _HEADER_SIZE + file.Trailer.LongLength + file.Grids.Sum(static g => _HEADER_SIZE + g.Bands[0].LongLength * _NODE_SIZE);
    if (size > Array.MaxLength)
      throw new ArgumentException($"The grids take {size} bytes, more than can be written.", nameof(file));

    var data = new byte[size];
    var output = new _Output(data, file.IsBigEndian);
    output.Count("NUM_OREC", _HEADER_RECORDS);
    output.Count("NUM_SREC", _HEADER_RECORDS);
    output.Count("NUM_FILE", file.Grids.Count);
    output.Text("GS_TYPE", file.Unit);
    output.Text("VERSION", file.Version);
    output.Text(_FromName(file.SaysDatum), file.SystemFrom);
    output.Text(_ToName(file.SaysDatum), file.SystemTo);
    output.Number("MAJOR_F", file.MajorAxisFrom);
    output.Number("MINOR_F", file.MinorAxisFrom);
    output.Number("MAJOR_T", file.MajorAxisTo);
    output.Number("MINOR_T", file.MinorAxisTo);

    foreach (var grid in file.Grids) {
      output.Text("SUB_NAME", grid.Name);
      output.Text("PARENT", grid.Parent);
      output.Text("CREATED", grid.Created);
      output.Text("UPDATED", grid.Updated);
      output.Number("S_LAT", grid.South);
      output.Number("N_LAT", grid.North);
      output.Number("E_LONG", grid.East);
      output.Number("W_LONG", grid.West);
      output.Number("LAT_INC", grid.LatitudeStep);
      output.Number("LONG_INC", grid.LongitudeStep);
      output.Count("GS_COUNT", grid.Bands[0].Length);
      for (var i = grid.Bands[0].Length - 1; i >= 0; --i)
        foreach (var band in grid.Bands)
          output.Single(band[i]);
    }

    output.Bytes(file.Trailer);
    return data;
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Four pictures for each grid.</summary>
  public static int ImageCount(Ntv2GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked(file.Grids.Count * Ntv2Grid.BandCount);
  }

  /// <summary>Draws the shifts of latitude of the first grid.</summary>
  public static RawImage ToRawImage(Ntv2GridFile file) => ToRawImage(file, 0);

  /// <summary>Draws one of the four numbers of one grid, all four of the first grid before those of the second.</summary>
  public static RawImage ToRawImage(Ntv2GridFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var grid = file.Grids[index / Ntv2Grid.BandCount];
    if (grid.Fault() is { } fault)
      throw new ArgumentException(fault, nameof(file));

    var band = index % Ntv2Grid.BandCount;
    return DatumShiftPicture.Draw(grid.Width, grid.Height, Array.ConvertAll(grid.Bands[band], static v => (double)v), _Entries(file, grid, band));
  }

  private static IEnumerable<(string Name, string Text)> _Entries(Ntv2GridFile file, Ntv2Grid grid, int band) {
    (string Name, string Text)[] texts = [
      ("Content", _BandNames[band]), ("GS_TYPE", file.Unit), ("VERSION", file.Version), ("SYSTEM_F", file.SystemFrom), ("SYSTEM_T", file.SystemTo),
      ("SUB_NAME", grid.Name), ("PARENT", grid.Parent), ("CREATED", grid.Created), ("UPDATED", grid.Updated),
    ];
    (string Name, double Value)[] numbers = [
      ("MAJOR_F", file.MajorAxisFrom), ("MINOR_F", file.MinorAxisFrom), ("MAJOR_T", file.MajorAxisTo), ("MINOR_T", file.MinorAxisTo),
      ("S_LAT", grid.South), ("N_LAT", grid.North), ("E_LONG", grid.East), ("W_LONG", grid.West), ("LAT_INC", grid.LatitudeStep), ("LONG_INC", grid.LongitudeStep),
    ];
    return texts.Where(static t => t.Text.Length > 0).Concat(numbers.Select(static n => (n.Name, DatumShiftPicture.Text(n.Value)))).Select(static e => (_PREFIX + e.Name, e.Item2));
  }

  /// <summary>Makes a file with one grid, whose shifts of latitude are a picture's grey samples.</summary>
  public static Ntv2GridFile FromRawImage(RawImage image) {
    var samples = Array.ConvertAll(DatumShiftPicture.Take(image), static v => double.IsNaN(v) ? 0 : (float)v);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    string Text(string name, string otherwise) => entries.TryGetValue(name, out var text) && text.Length <= _NAME_SIZE && text.All(static c => c <= 255) ? text : otherwise;
    double Number(string name, double otherwise) => DatumShiftPicture.Number(entries, name) ?? otherwise;

    // A grid that refined another one stands for itself now.
    var placed = new Ntv2Grid {
      Name = Text("SUB_NAME", "GRID"), Created = Text("CREATED", ""), Updated = Text("UPDATED", ""),
      South = Number("S_LAT", double.NaN), North = Number("N_LAT", double.NaN), East = Number("E_LONG", double.NaN), West = Number("W_LONG", double.NaN),
      LatitudeStep = Number("LAT_INC", 0), LongitudeStep = Number("LONG_INC", 0),
      Bands = [samples, new float[samples.Length], new float[samples.Length], new float[samples.Length]],
    };
    var isPlaced = placed.Width == image.Width && placed.Height == image.Height;
    var step = DatumShiftPicture.DefaultStep(image.Width, image.Height) * 3600;
    return new() {
      Unit = isPlaced ? Text("GS_TYPE", "SECONDS") : "SECONDS", Version = Text("VERSION", "NTv2.0"),
      SystemFrom = Text("SYSTEM_F", "WGS84"), SystemTo = Text("SYSTEM_T", "WGS84"),
      MajorAxisFrom = Number("MAJOR_F", 6378137), MinorAxisFrom = Number("MINOR_F", 6356752.314),
      MajorAxisTo = Number("MAJOR_T", 6378137), MinorAxisTo = Number("MINOR_T", 6356752.314),
      Grids = [isPlaced ? placed : new() {
        Name = placed.Name, Created = placed.Created, Updated = placed.Updated,
        South = 0, North = (image.Height - 1) * step, East = -(image.Width - 1) * step, West = 0,
        LatitudeStep = step, LongitudeStep = step, Bands = placed.Bands,
      }],
    };
  }
}
