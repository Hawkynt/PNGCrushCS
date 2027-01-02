using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.ExchangeGrid;

/// <summary>A grid as GRASS GIS exchanges it with <c>r.in.ascii</c> and <c>r.out.ascii</c> (.asc, .txt), as text.</summary>
/// <remarks>Built from the manual pages of GRASS GIS and GDAL's <c>aaigriddataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class GrassAsciiGridFile :
    IImageFormatReader<GrassAsciiGridFile>, IImageToRawImage<GrassAsciiGridFile>,
    IImageFromRawImage<GrassAsciiGridFile>, IImageFormatWriter<GrassAsciiGridFile>,
    IImageInfoReader<GrassAsciiGridFile> {

  private const string _PREFIX = "GRASS.";
  private const string _USUAL_NULL = "*";
  private const string _WRITTEN_NULL = "-9999";

  /// <summary>The blank of Surfer, which is no data in every grid.</summary>
  private const float _SURFER_BLANK = 1.70141E+38f;

  private static readonly string[] _Required = ["north", "south", "east", "west", "rows", "cols"];
  private static readonly string[] _Types = ["int", "float", "double"];

  static string IImageFormatMetadata<GrassAsciiGridFile>.PrimaryExtension => ".asc";
  static string[] IImageFormatMetadata<GrassAsciiGridFile>.FileExtensions => [".asc", ".txt"];
  static GrassAsciiGridFile IImageFormatReader<GrassAsciiGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<GrassAsciiGridFile>.ToBytes(GrassAsciiGridFile file) => ToBytes(file);

  /// <summary>The northern edge.</summary>
  public double North { get; init; }

  /// <summary>The southern edge.</summary>
  public double South { get; init; }

  /// <summary>The eastern edge.</summary>
  public double East { get; init; }

  /// <summary>The western edge.</summary>
  public double West { get; init; }

  /// <summary>How many columns the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has.</summary>
  public int Height { get; init; }

  /// <summary>The word or number for a cell without data, or <c>null</c> where the header has none, which stands for an asterisk.</summary>
  public string? Null { get; init; }

  /// <summary><c>int</c>, <c>float</c> or <c>double</c>, or <c>null</c> where the header does not say.</summary>
  public string? Type { get; init; }

  /// <summary>What every number is multiplied by.</summary>
  public double Multiplier { get; init; } = 1;

  /// <summary>The numbers as written, highest row first, from west to east, with not-a-number for cells without data.</summary>
  public double[] Numbers { get; init; } = [];

  /// <summary>The numbers times the multiplier.</summary>
  public double[] GetValues() => Array.ConvertAll(this.Numbers, n => n * this.Multiplier);

  /// <summary>Whether the first two lines state edges or sizes; a start that ends before that leaves the extension to decide.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var position = 0;
    for (var i = 0; i < 2; ++i) {
      if (!GridText.NextLine(header, ref position, out var line))
        return header.IsEmpty ? false : null;

      var isCut = position == header.Length && !GridText.EndsWithLine(header);
      var colon = line.IndexOf((byte)':');
      var name = Encoding.Latin1.GetString(colon < 0 ? line : line[..colon]).Trim();
      if (colon < 0)
        return isCut && _Required.Any(r => r.StartsWith(name, StringComparison.OrdinalIgnoreCase)) ? null : false;
      if (!_Required.Contains(name, StringComparer.OrdinalIgnoreCase))
        return false;

      var value = line[(colon + 1)..].TrimStart(" \t"u8);
      if (value.IsEmpty)
        return isCut ? null : false;
      if (!char.IsAsciiDigit((char)value[0]) && value[0] is not ((byte)'-' or (byte)'+' or (byte)'.'))
        return false;
    }

    return true;
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static GrassAsciiGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static GrassAsciiGridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the numbers so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid.GetValues(), 1, DatumShiftPicture.WholeSteps, grid._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static GrassAsciiGridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    var stated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var position = 0;
    while (true) {
      var next = position;
      if (!GridText.NextLine(data, ref next, out var line))
        break;

      var colon = line.IndexOf((byte)':');
      if (colon < 0 && !GridText.IsBlank(line))
        break;

      position = next;
      if (colon < 0)
        continue;

      var at = colon + 1;
      stated.TryAdd(GridText.Decode(line[..colon]).Trim(), GridText.Decode(ArcInfoAsciiGridHeader.NextToken(line, ref at)));
    }

    string Text(string name) => stated.TryGetValue(name, out var text) ? text : throw new InvalidDataException($"The header of the GRASS grid has no {name}.");
    int Count(string name) => int.TryParse(Text(name), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
      ? count
      : throw new InvalidDataException($"The header's {name} is \"{Text(name)}\", not a count of cells.");
    double Edge(string name, char positive, char negative) => _Edge(Text(name), positive, negative)
      ?? throw new InvalidDataException($"The header's {name} is \"{Text(name)}\", neither a number nor an angle.");

    var (width, height) = (Count("cols"), Count("rows"));
    var multiplier = 1d;
    if (stated.TryGetValue("multiplier", out var factor) && !(double.TryParse(factor, NumberStyles.Float, CultureInfo.InvariantCulture, out multiplier) && double.IsFinite(multiplier)))
      throw new InvalidDataException($"The header's multiplier is \"{factor}\", no finite number.");

    var type = stated.TryGetValue("type", out var word)
      ? _Types.FirstOrDefault(t => word.StartsWith(t, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException($"The header's type is \"{word}\".")
      : null;

    if (stated.TryGetValue("null", out var empty) && empty.Length > 0 && !_IsWord(empty))
      throw new InvalidDataException($"The header's null is \"{empty}\", no single word of ASCII without a colon.");

    var header = new GrassAsciiGridFile {
      North = Edge("north", 'N', 'S'), South = Edge("south", 'N', 'S'), East = Edge("east", 'E', 'W'), West = Edge("west", 'E', 'W'),
      Width = width, Height = height, Null = string.IsNullOrEmpty(empty) ? null : empty, Type = type, Multiplier = multiplier,
    };

    // Every number takes a character at least, and all but the last a blank, which bounds what the header can claim.
    var count = (long)width * height;
    var most = (data.Length - position + 1) / 2;
    if (count > most && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} cells, more than the {data.Length - position} bytes after it can hold.");

    var gap = header.Null ?? _USUAL_NULL;
    var gapNumber = ArcInfoAsciiGridHeader.TryNumber(Encoding.UTF8.GetBytes(gap), out var number, out _) ? number : double.NaN;
    var numbers = new double[(int)Math.Min(count, most)];
    var filled = 0;
    while (ArcInfoAsciiGridHeader.NextToken(data, ref position) is { IsEmpty: false } token) {
      // The start of a file may end within a number, but what reads as the last one is taken for whole.
      if (allowPartial && position == data.Length && !(filled == count - 1 && (ArcInfoAsciiGridHeader.Is(token, gap) || ArcInfoAsciiGridHeader.TryNumber(token, out _, out _))))
        break;
      if (filled == count)
        throw new InvalidDataException($"More numbers follow the {width}x{height} cells the header states.");

      numbers[filled++] = _Number(token, gap, gapNumber);
    }

    if (filled < count && !allowPartial)
      throw new InvalidDataException($"The grid ends after {filled} of {count} numbers.");

    return header._With(numbers[..filled]);
  }

  private GrassAsciiGridFile _With(double[] numbers) => new() {
    North = this.North, South = this.South, East = this.East, West = this.West, Width = this.Width, Height = this.Height,
    Null = this.Null, Type = this.Type, Multiplier = this.Multiplier, Numbers = numbers,
  };

  /// <summary>Whether a text can stand for no data; a colon would make a line of the header of it.</summary>
  private static bool _IsWord(string text) => text.Length > 0 && text.All(static c => c is > ' ' and <= '~' and not ':');

  private static double _Number(ReadOnlySpan<byte> token, string gap, double gapNumber) {
    if (ArcInfoAsciiGridHeader.Is(token, gap))
      return double.NaN;
    if (!ArcInfoAsciiGridHeader.TryNumber(token, out var number, out _) || double.IsInfinity(number))
      throw new InvalidDataException($"\"{GridText.Decode(token)}\" is not a number.");

    return number == gapNumber || (float)number == _SURFER_BLANK ? double.NaN : number;
  }

  /// <summary>A number, or an angle of degrees, minutes and seconds with a letter for the hemisphere.</summary>
  private static double? _Edge(string text, char positive, char negative) {
    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
      return double.IsFinite(number) ? number : null;
    if (text.Length < 2)
      return null;

    var hemisphere = char.ToUpperInvariant(text[^1]);
    if (hemisphere != positive && hemisphere != negative)
      return null;

    var parts = text[..^1].Split(':');
    if (parts.Length > 3)
      return null;

    var angle = 0d;
    for (var i = 0; i < parts.Length; ++i) {
      if (!double.TryParse(parts[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var part) || (i == 0 ? part > 360 : part >= 60))
        return null;

      angle += part / (i == 0 ? 1 : i == 1 ? 60 : 3600);
    }

    return hemisphere == negative ? -angle : angle;
  }

  /// <summary>Writes a grid. Every number reads back as itself.</summary>
  public static byte[] ToBytes(GrassAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (!new[] { file.North, file.South, file.East, file.West, file.Multiplier }.All(double.IsFinite))
      throw new ArgumentException("A number of the header is not finite.", nameof(file));
    if (file.Type != null && !_Types.Contains(file.Type))
      throw new ArgumentException($"The type \"{file.Type}\" is none of GRASS.", nameof(file));
    if (file.Null is { } word && !_IsWord(word))
      throw new ArgumentException("What stands for no data is no single word of ASCII without a colon.", nameof(file));

    var stated = file.Null ?? (file.Numbers.Any(double.IsNaN) ? _WRITTEN_NULL : null);
    var gap = stated ?? _USUAL_NULL;
    var gapNumber = ArcInfoAsciiGridHeader.TryNumber(Encoding.ASCII.GetBytes(gap), out var number, out _) ? number : double.NaN;
    var text = new StringBuilder(checked(file.Numbers.Length * 4 + 256));
    text.Append(CultureInfo.InvariantCulture, $"north: {file.North:R}\nsouth: {file.South:R}\neast: {file.East:R}\nwest: {file.West:R}\nrows: {file.Height}\ncols: {file.Width}\n");
    if (stated != null)
      text.Append("null: ").Append(stated).Append('\n');
    if (file.Type != null)
      text.Append("type: ").Append(file.Type).Append('\n');
    if (file.Multiplier != 1)
      text.Append(CultureInfo.InvariantCulture, $"multiplier: {file.Multiplier:R}\n");

    for (var i = 0; i < file.Numbers.Length; ++i) {
      var value = file.Numbers[i];
      if (double.IsInfinity(value) || value == gapNumber || (float)value == _SURFER_BLANK)
        throw new ArgumentException($"The number {value} is infinite or stands for no data.", nameof(file));

      text.Append(double.IsNaN(value) ? gap : DatumShiftPicture.Text(value)).Append(i % file.Width == file.Width - 1 ? '\n' : ' ');
    }

    return Encoding.ASCII.GetBytes(text.ToString());
  }

  private static void _CheckSize(GrassAsciiGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Numbers.Length)
      throw new ArgumentException($"The grid holds {file.Numbers.Length} numbers for {file.Width}x{file.Height} cells.", nameof(file));
  }

  /// <summary>Whether numbers that are grey samples have sixteen bits, which a type with fractions stands for.</summary>
  private bool _IsDeep => this.Type is "float" or "double";

  /// <summary>Draws the grid in grey, with cells that hold no data transparent.</summary>
  public static RawImage ToRawImage(GrassAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new[] { (nameof(North), file.North), (nameof(South), file.South), (nameof(East), file.East), (nameof(West), file.West) }
      .Select(static e => (_PREFIX + e.Item1, DatumShiftPicture.Text(e.Item2)));
    return DatumShiftPicture.Draw(file.Width, file.Height, file.GetValues(), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  public static GrassAsciiGridFile FromRawImage(RawImage image) {
    var samples = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    return new() {
      Width = image.Width, Height = image.Height, Numbers = samples, Type = DatumShiftPicture.IsDeep(image) ? "float" : "int",
      North = DatumShiftPicture.Number(entries, nameof(North)) ?? image.Height, South = DatumShiftPicture.Number(entries, nameof(South)) ?? 0,
      East = DatumShiftPicture.Number(entries, nameof(East)) ?? image.Width, West = DatumShiftPicture.Number(entries, nameof(West)) ?? 0,
    };
  }
}
