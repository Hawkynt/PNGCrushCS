using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.TerrainGrid;

/// <summary>A grid of Landmark's ZMap Plus (.zmap, .dat), as text.</summary>
/// <remarks>Built from David M. Baker's description of the format and GDAL's <c>zmapdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class ZMapGridFile :
    IImageFormatReader<ZMapGridFile>, IImageToRawImage<ZMapGridFile>,
    IImageFromRawImage<ZMapGridFile>, IImageFormatWriter<ZMapGridFile>,
    IImageInfoReader<ZMapGridFile> {

  private const string _PREFIX = "ZMap.";
  private const string _GRID = "GRID";
  private const double _DEFAULT_NO_DATA = 1e30;

  /// <summary>The widest field and the largest number of decimals read; GDAL takes fields below 40.</summary>
  private const int _WIDEST_FIELD = 255;

  /// <summary>The remark that tells 16-bit samples too dark to show their depth from 8-bit ones.</summary>
  private const string _DEEP_REMARK = " Grey samples of 16 bits";

  static string IImageFormatMetadata<ZMapGridFile>.PrimaryExtension => ".zmap";
  static string[] IImageFormatMetadata<ZMapGridFile>.FileExtensions => [".zmap", ".dat", ".zyc", ".zycor"];
  static ZMapGridFile IImageFormatReader<ZMapGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<ZMapGridFile>.ToBytes(ZMapGridFile file) => ToBytes(file);

  /// <summary>The remarks in front of the header, without the exclamation mark that opens each.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary>The name the grid has in its header.</summary>
  public string Name { get; init; } = "GRID FILE";

  /// <summary>How many columns the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has.</summary>
  public int Height { get; init; }

  /// <summary>How many values a line holds at most.</summary>
  public int ValuesPerLine { get; init; } = 4;

  /// <summary>How many characters a value takes. The writer takes more where a value needs them.</summary>
  public int FieldWidth { get; init; } = 20;

  /// <summary>How many decimals a value has; where it is written without a decimal point, they are its last digits.</summary>
  public int Decimals { get; init; } = 7;

  /// <summary>The column of the first character of a line that belongs to a value, from 1.</summary>
  public int StartColumn { get; init; } = 1;

  /// <summary>The value of a node without data, or <c>null</c> where <see cref="NoDataText"/> stands for it.</summary>
  public double? NoData { get; init; }

  /// <summary>The word for a node without data; it counts where <see cref="NoData"/> is missing.</summary>
  public string NoDataText { get; init; } = "";

  /// <summary>The smallest X, as the header states it.</summary>
  public double MinimumX { get; init; }

  /// <summary>The largest X, as the header states it.</summary>
  public double MaximumX { get; init; }

  /// <summary>The smallest Y, as the header states it.</summary>
  public double MinimumY { get; init; }

  /// <summary>The largest Y, as the header states it.</summary>
  public double MaximumY { get; init; }

  /// <summary>The values, highest row first, from west to east, with not-a-number for nodes without data.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Whether the first line that is no remark opens the header of a grid; a start that ends before it leaves the extension to decide.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length > 0 && header[0] is not ((byte)'!' or (byte)'@'))
      return false;

    var position = 0;
    while (_NextLine(header, ref position, out var line)) {
      if (_IsSkipped(line))
        continue;
      if (line[0] != '@')
        return false;

      return _IsGrid(_Fields(line)) ? true : position < header.Length || _EndsWithLine(header) ? false : null;
    }

    return null;
  }

  private static bool _IsGrid(string[] fields) => fields.Length >= 3 && fields[^2].Equals(_GRID, StringComparison.OrdinalIgnoreCase);

  /// <summary>The next line without its end, or <c>false</c> at the end of the data.</summary>
  private static bool _NextLine(ReadOnlySpan<byte> data, ref int position, out ReadOnlySpan<byte> line) {
    line = data[position..];
    if (line.IsEmpty)
      return false;

    var length = line.IndexOfAny((byte)'\n', (byte)'\r');
    if (length < 0) {
      position = data.Length;
      return true;
    }

    position += length + 1;
    if (line[length] == '\r' && position < data.Length && data[position] == '\n')
      ++position;

    line = line[..length];
    return true;
  }

  private static bool _EndsWithLine(ReadOnlySpan<byte> data) => data[^1] is (byte)'\n' or (byte)'\r';

  /// <summary>Whether a line is empty or a remark: RMS opens some with a plus, which may also be the sign of a value.</summary>
  private static bool _IsSkipped(ReadOnlySpan<byte> line)
    => line.Trim((byte)' ').IsEmpty || line[0] == '!' || line[0] == '+' && (line.Length == 1 || line[1] != '.' && !char.IsAsciiDigit((char)line[1]));

  /// <summary>Text as UTF-8, and as Latin-1 where that fails.</summary>
  private static string _Text(ReadOnlySpan<byte> data) {
    try {
      return new UTF8Encoding(false, true).GetString(data);
    } catch (DecoderFallbackException) {
      return Encoding.Latin1.GetString(data);
    }
  }

  /// <summary>What lies between the commas of a header line; a comma may also follow the last field.</summary>
  private static string[] _Fields(ReadOnlySpan<byte> line) {
    var fields = _Text(line).Split(',', StringSplitOptions.TrimEntries);
    return fields.Length > 1 && fields[^1].Length == 0 ? fields[..^1] : fields;
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static ZMapGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static ZMapGridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid.Values, 1, DatumShiftPicture.WholeSteps, grid._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static ZMapGridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (MatchesSignature(data) == false)
      throw new InvalidDataException("Not a ZMap Plus grid: no line with @ and the type GRID opens its header.");

    var position = 0;
    var comments = new List<string>();
    var first = _HeaderLine(data, ref position, comments);
    if (!_IsGrid(first) || first[0].Length == 0 || first[0][0] != '@')
      throw new InvalidDataException("Not a ZMap Plus grid: no line with @ and the type GRID opens its header.");

    var format = _HeaderLine(data, ref position, comments);
    var place = _HeaderLine(data, ref position, comments);
    if (format.Length < 5 || place.Length < 6)
      throw new InvalidDataException("A line of the ZMap Plus header has too few fields.");

    // A line of zeros comes before the @ that ends the header.
    if (_HeaderLine(data, ref position, comments)[0] is not ['@', ..] && _HeaderLine(data, ref position, comments)[0] is not ['@', ..])
      throw new InvalidDataException("The ZMap Plus header does not end with @.");

    var (width, height) = (_Count(place[1], int.MaxValue, "columns"), _Count(place[0], int.MaxValue, "rows"));
    var header = new ZMapGridFile {
      Comments = comments, Name = string.Join(',', first[..^2])[1..].Trim(), Width = width, Height = height,
      ValuesPerLine = _Count(first[^1], int.MaxValue, "values to a line"),
      FieldWidth = _Count(format[0], _WIDEST_FIELD, "characters to a value"),
      NoData = format[1].Length == 0 ? null : _Number(format[1], "value without data"),
      NoDataText = format[2],
      Decimals = format[3] == "0" ? 0 : _Count(format[3], _WIDEST_FIELD, "decimals"),
      StartColumn = _Count(format[4], _WIDEST_FIELD, "characters before the first value"),
      MinimumX = _Number(place[2], "smallest X"), MaximumX = _Number(place[3], "largest X"),
      MinimumY = _Number(place[4], "smallest Y"), MaximumY = _Number(place[5], "largest Y"),
    };

    if (header.NoData == null && !_IsWord(header.NoDataText))
      throw new InvalidDataException($"The header's word for a node without data is \"{header.NoDataText}\", no single word.");

    // Every value takes a character at least, which bounds what the header can claim.
    var count = (long)width * height;
    var left = data.Length - position;
    if (count > left && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} nodes, more than the {left} bytes after it can hold.");

    var values = new double[(int)Math.Min(count, left)];
    var filled = 0;
    var decimals = Math.Pow(10, header.Decimals);
    while (_NextLine(data, ref position, out var line)) {
      if (_IsSkipped(line))
        continue;

      // The start of a file may end within a value.
      var isCut = allowPartial && position == data.Length && !_EndsWithLine(data);

      var isFixed = _HasTouchingValues(line, header.FieldWidth);
      if (isFixed) {
        line = line.TrimEnd((byte)' ');
        line = line[Math.Min(header.StartColumn - 1, line.Length)..];
        if (isCut && line.Length % header.FieldWidth != 0)
          break;
        if (line.Length % header.FieldWidth != 0)
          throw new InvalidDataException($"A line of {line.Length} characters holds no whole number of values of {header.FieldWidth}.");
      }

      for (var at = 0; ;) {
        var token = isFixed ? _NextField(line, header.FieldWidth, ref at) : ArcInfoAsciiGridHeader.NextToken(line, ref at);
        if (token.IsEmpty || isCut && at >= line.Length && filled < count - 1)
          break;

        if (filled == count)
          throw new InvalidDataException($"More values follow the {width}x{height} nodes the header states.");

        // Columns from west to east, each from north to south; the start of a file is only looked through for its range.
        values[values.Length == count ? filled % height * width + filled / height : filled] = header._Value(token, decimals);
        ++filled;
      }
    }

    if (filled < count && !allowPartial)
      throw new InvalidDataException($"The grid ends after {filled} of {count} values.");

    return header._With(allowPartial && filled < count ? _Seen(values, filled, width, height, count) : values);
  }

  /// <summary>The next value of a line whose fields go by their width alone; empty at its end.</summary>
  private static ReadOnlySpan<byte> _NextField(ReadOnlySpan<byte> line, int width, ref int at) {
    if (at >= line.Length)
      return default;

    var field = line.Slice(at, width).Trim((byte)' ');
    at += width;
    return field.IsEmpty ? throw new InvalidDataException("A value between others is missing.") : field;
  }

  /// <summary>The values found in the start of a file, in any order.</summary>
  private static double[] _Seen(double[] values, int filled, int width, int height, long count) {
    if (values.Length != count)
      return values[..filled];

    var seen = new double[filled];
    for (var i = 0; i < filled; ++i)
      seen[i] = values[i % height * width + i / height];

    return seen;
  }

  private ZMapGridFile _With(double[] values) => new() {
    Comments = this.Comments, Name = this.Name, Width = this.Width, Height = this.Height, ValuesPerLine = this.ValuesPerLine,
    FieldWidth = this.FieldWidth, Decimals = this.Decimals, StartColumn = this.StartColumn, NoData = this.NoData, NoDataText = this.NoDataText,
    MinimumX = this.MinimumX, MaximumX = this.MaximumX, MinimumY = this.MinimumY, MaximumY = this.MaximumY, Values = values,
  };

  /// <summary>The fields of the next header line; remarks on the way are kept.</summary>
  private static string[] _HeaderLine(ReadOnlySpan<byte> data, ref int position, List<string> comments) {
    while (_NextLine(data, ref position, out var line))
      if (!_IsSkipped(line))
        return _Fields(line);
      else if (line.StartsWith("!"u8))
        comments.Add(_Text(line[1..]));

    throw new InvalidDataException("The ZMap Plus grid ends within its header.");
  }

  private static int _Count(string field, int most, string what)
    => int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count >= 1 && count <= most
      ? count
      : throw new InvalidDataException($"The header's number of {what} is \"{field}\".");

  private static double _Number(string field, string what)
    => double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
      ? number
      : throw new InvalidDataException($"The header's {what} is \"{field}\", no finite number.");

  /// <summary>Whether two values of a line have no blank between them.</summary>
  /// <remarks>The second of them then fills its field, so the two together are longer than one.</remarks>
  private static bool _HasTouchingValues(ReadOnlySpan<byte> line, int width) {
    for (var at = 0; ArcInfoAsciiGridHeader.NextToken(line, ref at) is { IsEmpty: false } token;)
      if (token.Length > width)
        return true;

    return false;
  }

  /// <summary>Whether a text, which may be empty, can stand in the place of a value.</summary>
  private static bool _IsWord(string text) => text.Length <= _WIDEST_FIELD && text.All(static c => c is > ' ' and <= '~');

  private double _Value(ReadOnlySpan<byte> token, double decimals) {
    if (this.NoData == null && this.NoDataText.Length > 0 && ArcInfoAsciiGridHeader.Is(token, this.NoDataText))
      return double.NaN;
    if (!ArcInfoAsciiGridHeader.TryNumber(token, out var value, out var hasPoint) || double.IsInfinity(value))
      throw new InvalidDataException($"\"{_Text(token)}\" is not a value.");
    if (value == this.NoData)
      return double.NaN;

    if (!hasPoint)
      value /= decimals;

    return value == this.NoData ? double.NaN : value;
  }

  /// <summary>Writes a grid. Every number reads back as itself, in wider fields than stated where it takes them.</summary>
  public static byte[] ToBytes(ZMapGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (file.ValuesPerLine < 1 || file.FieldWidth is < 1 or > _WIDEST_FIELD || file.Decimals is < 0 or > _WIDEST_FIELD || file.StartColumn is < 1 or > _WIDEST_FIELD)
      throw new ArgumentException("The header's layout of the lines is out of range.", nameof(file));
    if (file.Comments.Append(file.Name).Any(static t => t.AsSpan().ContainsAny('\n', '\r')))
      throw new ArgumentException("Neither the name nor a remark of a ZMap Plus grid may hold a line end.", nameof(file));
    if (file.NoDataText.AsSpan().ContainsAny(',', '\r', '\n') || file.NoData == null && !_IsWord(file.NoDataText))
      throw new ArgumentException("The word for a node without data may hold neither blanks nor commas.", nameof(file));
    if (!new[] { file.MinimumX, file.MaximumX, file.MinimumY, file.MaximumY, file.NoData ?? 0 }.All(double.IsFinite))
      throw new ArgumentException("A number of the header is not finite.", nameof(file));

    var noData = file.NoData ?? (file.NoDataText.Length == 0 ? _DEFAULT_NO_DATA : null);
    var gap = noData is { } number ? _Text(number, file) : file.NoDataText;
    var fields = new string[file.Values.Length];
    var longest = gap.Length;
    for (var i = 0; i < fields.Length; ++i) {
      var value = file.Values[i];
      if (double.IsInfinity(value) || value == noData)
        throw new ArgumentException($"The value {value} is infinite or stands for no data.", nameof(file));

      fields[i] = double.IsNaN(value) ? gap : _Text(value, file);
      longest = Math.Max(longest, fields[i].Length);
    }

    var width = longest > file.FieldWidth ? longest + 1 : file.FieldWidth;
    var text = new StringBuilder(checked(fields.Length * width + 1024));
    foreach (var comment in file.Comments)
      text.Append('!').Append(comment).Append('\n');

    text.Append(CultureInfo.InvariantCulture, $"@{file.Name}, {_GRID}, {file.ValuesPerLine}\n")
      .Append(CultureInfo.InvariantCulture, $"{width}, {(noData == null ? "" : gap)}, {file.NoDataText}, {file.Decimals}, {file.StartColumn}\n")
      .Append(CultureInfo.InvariantCulture, $"{file.Height}, {file.Width}, {file.MinimumX:R}, {file.MaximumX:R}, {file.MinimumY:R}, {file.MaximumY:R}\n")
      .Append("0.0, 0.0, 0.0\n@\n");

    for (var x = 0; x < file.Width; ++x)
      for (var y = 0; y < file.Height; ++y) {
        if (y % file.ValuesPerLine == 0)
          text.Append(' ', file.StartColumn - 1);

        var field = fields[y * file.Width + x];
        text.Append(' ', width - field.Length).Append(field);
        if (y == file.Height - 1 || y % file.ValuesPerLine == file.ValuesPerLine - 1)
          text.Append('\n');
      }

    return new UTF8Encoding(false).GetBytes(text.ToString());
  }

  /// <summary>A number with the decimals the header states, or with a point and as many digits as it takes.</summary>
  private static string _Text(double value, ZMapGridFile file) {
    Span<char> usual = stackalloc char[_WIDEST_FIELD];
    if (value.TryFormat(usual[..file.FieldWidth], out var length, "F" + file.Decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
        && double.Parse(usual[..length], CultureInfo.InvariantCulture) == value)
      return usual[..length].ToString();

    var text = DatumShiftPicture.Text(value);
    var exponent = text.IndexOf('E');
    return text.Contains('.') ? text : text.Insert(exponent < 0 ? text.Length : exponent, ".0");
  }

  private static void _CheckSize(ZMapGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
  }

  private bool _IsDeep => this.Comments.Contains(_DEEP_REMARK);

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(ZMapGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)> { (_PREFIX + nameof(Name), file.Name) };
    if (file.Comments.Count > 0)
      entries.Add((_PREFIX + nameof(Comments), string.Join('\n', file.Comments)));
    foreach (var (name, number) in new[] {
      (nameof(MinimumX), file.MinimumX), (nameof(MaximumX), file.MaximumX), (nameof(MinimumY), file.MinimumY), (nameof(MaximumY), file.MaximumY),
    })
      entries.Add((_PREFIX + name, DatumShiftPicture.Text(number)));

    return DatumShiftPicture.Draw(file.Width, file.Height, file.Values, entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  public static ZMapGridFile FromRawImage(RawImage image) {
    var values = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var comments = entries.TryGetValue(nameof(Comments), out var remarks)
      ? remarks.ReplaceLineEndings("\n").Split('\n').Where(static c => c != _DEEP_REMARK).ToList()
      : [];
    if (DatumShiftPicture.IsDeep(image) && !values.Any(static v => v > byte.MaxValue))
      comments.Add(_DEEP_REMARK);

    return new() {
      Width = image.Width, Height = image.Height, Values = values, Comments = comments, NoData = _DEFAULT_NO_DATA,
      Name = entries.TryGetValue(nameof(Name), out var name) && !name.AsSpan().ContainsAny('\n', '\r') ? name : "GRID FILE",
      MinimumX = DatumShiftPicture.Number(entries, nameof(MinimumX)) ?? 0, MaximumX = DatumShiftPicture.Number(entries, nameof(MaximumX)) ?? image.Width,
      MinimumY = DatumShiftPicture.Number(entries, nameof(MinimumY)) ?? 0, MaximumY = DatumShiftPicture.Number(entries, nameof(MaximumY)) ?? image.Height,
    };
  }
}
