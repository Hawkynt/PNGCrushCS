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

/// <summary>A Grid eXchange File of Geosoft (.gxf), revisions 1 to 3: a grid as text, with plain or base-90 numbers.</summary>
/// <remarks>Built from Geosoft's description of revision 3 and GDAL's <c>gxfopen.c</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class GxfGridFile :
    IImageFormatReader<GxfGridFile>, IImageToRawImage<GxfGridFile>,
    IImageFromRawImage<GxfGridFile>, IImageFormatWriter<GxfGridFile>,
    IImageInfoReader<GxfGridFile> {

  private const string _PREFIX = "GXF.";
  private const string _USUAL_DUMMY = "-1e32";

  /// <summary>The remark that tells 16-bit samples too dark to show their depth from 8-bit ones.</summary>
  private const string _DEEP_REMARK = "Grey samples of 16 bits";

  private const int _LONGEST_LINE = 80;
  private const int _BASE = 90;
  private const byte _ZERO = (byte)'%';
  private const byte _EMPTY = (byte)'!';
  private const byte _REPEAT = (byte)'"';

  /// <summary>The most digits whose numbers a double holds exactly.</summary>
  public const int MostDigits = 8;

  /// <summary>How far into a file the labels are looked for to recognise it.</summary>
  private const int _SIGNATURE_WINDOW = 65536;

  static string IImageFormatMetadata<GxfGridFile>.PrimaryExtension => ".gxf";
  static string[] IImageFormatMetadata<GxfGridFile>.FileExtensions => [".gxf"];
  static GxfGridFile IImageFormatReader<GxfGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<GxfGridFile>.ToBytes(GxfGridFile file) => ToBytes(file);

  /// <summary>The lines in front of the grid that belong to no label.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary>The title, without quotes.</summary>
  public string Title { get; init; } = "";

  /// <summary>How many columns the grid has as a picture, which are its rows where <see cref="Sense"/> lets them run up or down.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has as a picture.</summary>
  public int Height { get; init; }

  /// <summary>Where the first point lies and where its row runs: 1 to 4 and -1 to -4.</summary>
  public int Sense { get; init; } = 1;

  /// <summary>The distance between the points of a stored row.</summary>
  public double PointSeparation { get; init; } = 1;

  /// <summary>The distance between stored rows.</summary>
  public double RowSeparation { get; init; } = 1;

  /// <summary>X of the lower left point.</summary>
  public double OriginX { get; init; }

  /// <summary>Y of the lower left point.</summary>
  public double OriginY { get; init; }

  /// <summary>How far the grid is turned, in degrees counter-clockwise.</summary>
  public double Rotation { get; init; }

  /// <summary>The name of the unit of length and its metres as the file states them, or <c>null</c>.</summary>
  public string? UnitLength { get; init; }

  /// <summary>The lines of the map projection: its name, its datum, its method with the parameters.</summary>
  public IReadOnlyList<string> MapProjection { get; init; } = [];

  /// <summary>The name and seven parameters of the way to WGS 84, or <c>null</c>.</summary>
  public string? MapDatumTransform { get; init; }

  /// <summary>What a number is multiplied by.</summary>
  public double Scale { get; init; } = 1;

  /// <summary>What is then added to it.</summary>
  public double Offset { get; init; }

  /// <summary>The name of the unit of the values, without quotes, or <c>null</c>.</summary>
  public string? ValueUnit { get; init; }

  /// <summary>The smallest number, as the file states it.</summary>
  public double? MinimumNumber { get; init; }

  /// <summary>The largest number, as the file states it.</summary>
  public double? MaximumNumber { get; init; }

  /// <summary>The number of a point without data as the file writes it, or <c>null</c>.</summary>
  public string? Dummy { get; init; }

  /// <summary>How many base-90 digits a number has, or 0 for plain numbers.</summary>
  public int Digits { get; init; }

  /// <summary>Labels this format does not know with the lines that follow them, such as those of users that open with <c>##</c>.</summary>
  public IReadOnlyList<string> OtherObjects { get; init; } = [];

  /// <summary>The numbers as written, highest row first, from left to right, with not-a-number for points without data.</summary>
  public double[] Numbers { get; init; } = [];

  /// <summary>The values: the numbers times the scale, plus the offset.</summary>
  public double[] GetValues() => Array.ConvertAll(this.Numbers, n => n * this.Scale + this.Offset);

  private bool _IsUpright => this.Sense is -1 or 2 or -3 or 4;
  private int _Points => this._IsUpright ? this.Height : this.Width;
  private int _Rows => this._IsUpright ? this.Width : this.Height;

  /// <summary>Makes a grid of base-90 numbers from values, highest row first, with not-a-number for points without data.</summary>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="values">The values, which are spread over all numbers the digits have.</param>
  /// <param name="digits">How many digits a number has; Geosoft recommends 4.</param>
  public static GxfGridFile FromValues(int width, int height, ReadOnlySpan<double> values, int digits = 4) {
    ArgumentOutOfRangeException.ThrowIfLessThan(digits, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, MostDigits);
    var (minimum, maximum) = (double.PositiveInfinity, double.NegativeInfinity);
    foreach (var value in values)
      if (double.IsInfinity(value))
        throw new ArgumentException("A value is infinite.", nameof(values));
      else if (!double.IsNaN(value))
        (minimum, maximum) = (Math.Min(minimum, value), Math.Max(maximum, value));

    var largest = Math.Pow(_BASE, digits) - 1;
    var span = maximum - minimum;
    if (double.IsPositiveInfinity(span))
      throw new ArgumentException("The values lie too far apart.", nameof(values));

    var (scale, offset) = span > 0 ? (span / largest, minimum) : (1, minimum <= maximum ? minimum : 0);
    if (scale == 0)
      scale = double.Epsilon;

    var numbers = new double[values.Length];
    for (var i = 0; i < numbers.Length; ++i)
      numbers[i] = double.IsNaN(values[i]) ? double.NaN : Math.Clamp(Math.Round((values[i] - offset) / scale), 0, largest);

    return new() { Width = width, Height = height, Digits = digits, Scale = scale, Offset = offset, Numbers = numbers };
  }

  /// <summary>Whether labels state the number of points and rows; text without them leaves the extension to decide.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    header = header[..Math.Min(header.Length, _SIGNATURE_WINDOW)];
    if (header.Contains((byte)0))
      return false;

    var (position, points, rows) = (0, false, false);
    while (GridText.NextLine(header, ref position, out var line)) {
      if (!line.StartsWith("#"u8))
        continue;

      var isPoints = _IsLabel(line, "#POIN");
      if (!isPoints && !_IsLabel(line, "#ROWS")) {
        if (_IsLabel(line, "#GRID"))
          return false;

        continue;
      }

      var at = position;
      if (!int.TryParse(ArcInfoAsciiGridHeader.NextToken(header, ref at), NumberStyles.None, CultureInfo.InvariantCulture, out _))
        return at == header.Length ? null : false;

      points |= isPoints;
      rows |= !isPoints;
      if (points && rows)
        return true;
    }

    return null;
  }

  /// <summary>Whether a line opens with a label, of which the first four letters count.</summary>
  private static bool _IsLabel(ReadOnlySpan<byte> line, string label) => line.Length >= label.Length && Ascii.EqualsIgnoreCase(line[..label.Length], label);

  /// <summary>Reads a grid from bytes.</summary>
  public static GxfGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static GxfGridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the numbers so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid.GetValues(), 1, DatumShiftPicture.WholeSteps, grid._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  // ------------------------------------------------------------------------------------------
  // The header
  // ------------------------------------------------------------------------------------------

  private static GxfGridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    var (title, unitLength, datumTransform, valueUnit, dummy) = ("", (string?)null, (string?)null, (string?)null, (string?)null);
    var (points, rows, sense, digits) = (0, 0, 1, 0);
    var (pointSeparation, rowSeparation, originX, originY, rotation, scale, offset) = (1d, 1d, 0d, 0d, 0d, 1d, 0d);
    var (minimum, maximum) = ((double?)null, (double?)null);
    var (comments, projection, others) = (new List<string>(), new List<string>(), new List<string>());
    var position = 0;
    while (true) {
      if (!GridText.NextLine(data, ref position, out var line))
        throw new InvalidDataException("Not a whole GXF grid: no line opens with #GRID.");

      if (!line.StartsWith("#"u8)) {
        if (!GridText.IsBlank(line))
          comments.Add(GridText.Decode(line).TrimEnd());

        continue;
      }

      if (_IsLabel(line, "#GRID"))
        break;

      switch (line.Length < 5 ? "" : Encoding.Latin1.GetString(line[1..5]).ToUpperInvariant()) {
        case "TITL":
          title = _Unquoted((_Data(data, ref position, true) ?? "").Trim());
          break;
        case "POIN":
          points = _Count(data, ref position, "points");
          break;
        case "ROWS":
          rows = _Count(data, ref position, "rows");
          break;
        case "PTSE":
          pointSeparation = _Number(data, ref position) ?? pointSeparation;
          break;
        case "RWSE":
          rowSeparation = _Number(data, ref position) ?? rowSeparation;
          break;
        case "XORI":
          originX = _Number(data, ref position) ?? originX;
          break;
        case "YORI":
          originY = _Number(data, ref position) ?? originY;
          break;
        case "ROTA":
          rotation = _Number(data, ref position) ?? rotation;
          break;
        case "ZMIN":
          minimum = _Number(data, ref position);
          break;
        case "ZMAX":
          maximum = _Number(data, ref position);
          break;
        case "SENS":
          sense = (int)Math.Clamp(_Number(data, ref position) ?? 1, -5, 5);
          if (sense is 0 or < -4 or > 4)
            throw new InvalidDataException("The grid's #SENSE is none of 1 to 4 and -1 to -4.");
          break;
        case "GTYP":
          var stated = _Number(data, ref position) ?? 0;
          if (stated is < 0 or > MostDigits || stated != Math.Floor(stated))
            throw new InvalidDataException($"Numbers of {stated} base-90 digits are not read, only of up to {MostDigits}.");
          digits = (int)stated;
          break;
        case "DUMM":
          dummy = _Data(data, ref position) is { } text ? _Fields(text)[0] : null;
          if (dummy != null && !_IsWord(dummy))
            throw new InvalidDataException($"The grid's #DUMMY is \"{dummy}\", no single word.");
          break;
        case "UNIT":
          unitLength = _Data(data, ref position)?.Trim();
          break;
        case "TRAN":
          if (_Data(data, ref position) is not { } transform)
            break;
          var fields = _Fields(transform);
          scale = _Number(fields[0]);
          offset = fields.Length > 1 ? _Number(fields[1]) : 0;
          valueUnit = fields.Length > 2 && fields[2].Length > 0 ? fields[2] : null;
          break;
        case "MAP_" when _IsLabel(line, "#MAP_P"):
          projection.Clear();
          while (projection.Count < 3 && _Data(data, ref position) is { } part)
            projection.Add(part.Trim());
          break;
        case "MAP_" when _IsLabel(line, "#MAP_D"):
          datumTransform = _Data(data, ref position)?.Trim();
          break;
        default:
          others.Add(GridText.Decode(line).TrimEnd());
          while (position < data.Length && data[position] != '#' && GridText.NextLine(data, ref position, out line))
            if (!GridText.IsBlank(line))
              others.Add(GridText.Decode(line).TrimEnd());
          break;
      }
    }

    if (points == 0 || rows == 0)
      throw new InvalidDataException("The GXF grid states no number of points or of rows.");

    var header = new GxfGridFile {
      Comments = comments, Title = title, Sense = sense, PointSeparation = pointSeparation, RowSeparation = rowSeparation, OriginX = originX, OriginY = originY,
      Rotation = rotation, UnitLength = unitLength, MapProjection = projection, MapDatumTransform = datumTransform, Scale = scale, Offset = offset, ValueUnit = valueUnit,
      MinimumNumber = minimum, MaximumNumber = maximum, Dummy = dummy, Digits = digits, OtherObjects = others,
    };
    var (width, height) = header._IsUpright ? (rows, points) : (points, rows);
    if ((long)width * height > Array.MaxLength / sizeof(double))
      throw new InvalidDataException($"A grid of {width}x{height} points is too large.");

    header = header._With(width, height, []);
    var body = data[position..];
    if (rows > body.Length && !allowPartial)
      throw new InvalidDataException($"The header states {rows} rows, more than the {body.Length} bytes after it can hold.");

    var numbers = new _Numbers(points, rows, body.Length, allowPartial);
    if (digits == 0)
      _ReadPlain(body, dummy, numbers);
    else
      _ReadPacked(body, digits, numbers);

    return header._With(width, height, numbers.IsWhole ? header._Turned(numbers.Values, true) : numbers.Values);
  }

  private GxfGridFile _With(int width, int height, double[] numbers) => new() {
    Comments = this.Comments, Title = this.Title, Width = width, Height = height, Sense = this.Sense, PointSeparation = this.PointSeparation, RowSeparation = this.RowSeparation,
    OriginX = this.OriginX, OriginY = this.OriginY, Rotation = this.Rotation, UnitLength = this.UnitLength, MapProjection = this.MapProjection,
    MapDatumTransform = this.MapDatumTransform, Scale = this.Scale, Offset = this.Offset, ValueUnit = this.ValueUnit, MinimumNumber = this.MinimumNumber,
    MaximumNumber = this.MaximumNumber, Dummy = this.Dummy, Digits = this.Digits, OtherObjects = this.OtherObjects, Numbers = numbers,
  };

  /// <summary>The next line of a label's data with those that continue it, or <c>null</c> where the next label follows.</summary>
  private static string? _Data(ReadOnlySpan<byte> data, ref int position, bool mayBeBlank = false) {
    while (position < data.Length && data[position] != '#' && GridText.NextLine(data, ref position, out var line)) {
      if (GridText.IsBlank(line) && !mayBeBlank)
        continue;

      var text = GridText.Decode(line).TrimEnd();
      while (text.EndsWith('\\') && position < data.Length && data[position] != '#' && GridText.NextLine(data, ref position, out line))
        text = text[..^1] + GridText.Decode(line).TrimEnd();

      if (mayBeBlank)
        return text;

      // A backslash that nothing follows continues nothing.
      text = text.TrimEnd('\\', ' ', '\t');
      if (text.Length > 0)
        return text;
    }

    return null;
  }

  private static int _Count(ReadOnlySpan<byte> data, ref int position, string what) {
    var text = _Data(data, ref position)?.Trim();
    return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
      ? count
      : throw new InvalidDataException($"The GXF grid's number of {what} is \"{text}\".");
  }

  private static double? _Number(ReadOnlySpan<byte> data, ref int position) => _Data(data, ref position) is { } text ? _Number(_Fields(text)[0]) : null;

  private static double _Number(string text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
      ? number
      : throw new InvalidDataException($"\"{text}\" is not a finite number.");

  /// <summary>The fields of a line, parted by blanks or a comma; those in quotes may hold either. There is always a first one.</summary>
  private static string[] _Fields(string line) {
    var fields = new List<string>();
    for (var at = 0; ;) {
      while (at < line.Length && char.IsWhiteSpace(line[at]))
        ++at;

      var isQuoted = at < line.Length && line[at] == '"';
      var start = isQuoted ? ++at : at;
      while (at < line.Length && (isQuoted ? line[at] != '"' : line[at] != ',' && !char.IsWhiteSpace(line[at])))
        ++at;

      fields.Add(line[start..at]);
      if (isQuoted && at < line.Length)
        ++at;
      while (at < line.Length && char.IsWhiteSpace(line[at]))
        ++at;
      if (at >= line.Length)
        return [.. fields];
      if (line[at] == ',')
        ++at;
    }
  }

  private static string _Unquoted(string text) => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

  // ------------------------------------------------------------------------------------------
  // The numbers
  // ------------------------------------------------------------------------------------------

  /// <summary>Takes numbers in the order of the file. Room is made as they come, for a header may claim anything.</summary>
  private sealed class _Numbers(int points, int rows, int bytes, bool allowPartial) {
    private double[] _values = new double[Math.Min((long)points * rows, bytes)];
    private int _filled;

    public bool AllowsPartial => allowPartial;
    public bool IsWhole => this._filled == (long)points * rows;
    public bool IsOneShort => this._filled == (long)points * rows - 1;
    public bool IsAtRowStart => this._filled % points == 0;
    public double[] Values => this._values.Length == this._filled ? this._values : this._values[..this._filled];

    public void Add(double number, int count) {
      if (count > points - this._filled % points)
        throw new InvalidDataException($"A run of {count} numbers goes beyond the {points} points of a row.");

      if (this._filled + count > this._values.Length)
        Array.Resize(ref this._values, (int)Math.Min((long)points * rows, Math.Max(this._values.Length * 2L, this._filled + (long)count)));

      this._values.AsSpan(this._filled, count).Fill(number);
      this._filled += count;
    }

    public InvalidDataException TooMany => new(this.IsWhole
      ? $"More numbers follow the {rows} rows of {points} points the header states."
      : $"More numbers follow in a line that ends a row of {points} points.");

    public void CheckEnd() {
      if (!this.IsWhole && !allowPartial)
        throw new InvalidDataException($"The grid ends after {this._filled} of {(long)points * rows} numbers.");
    }
  }

  private static void _ReadPlain(ReadOnlySpan<byte> data, string? dummy, _Numbers numbers) {
    var dummyNumber = dummy != null && ArcInfoAsciiGridHeader.TryNumber(Encoding.UTF8.GetBytes(dummy), out var stated, out _) ? stated : double.NaN;
    var position = 0;
    while (!numbers.IsWhole && GridText.NextLine(data, ref position, out var line)) {
      var isFirst = true;
      for (var at = 0; ArcInfoAsciiGridHeader.NextToken(line, ref at) is { IsEmpty: false } token; isFirst = false) {
        // The start of a file may end within a number, but what reads as the last one is taken for whole.
        if (numbers.AllowsPartial && position == data.Length && at == line.Length && !GridText.EndsWithLine(data)
            && !(numbers.IsOneShort && (dummy != null && ArcInfoAsciiGridHeader.Is(token, dummy) || ArcInfoAsciiGridHeader.TryNumber(token, out _, out _))))
          return;
        if (!isFirst && numbers.IsAtRowStart)
          throw numbers.TooMany;

        var number = double.NaN;
        if ((dummy == null || !ArcInfoAsciiGridHeader.Is(token, dummy)) && (!ArcInfoAsciiGridHeader.TryNumber(token, out number, out _) || double.IsInfinity(number)))
          throw new InvalidDataException($"\"{GridText.Decode(token)}\" is not a number.");

        numbers.Add(number == dummyNumber ? double.NaN : number, 1);
      }
    }

    numbers.CheckEnd();
  }

  private static void _ReadPacked(ReadOnlySpan<byte> data, int digits, _Numbers numbers) {
    var position = 0;
    var (isCount, count) = (false, 0);
    while (!numbers.IsWhole && GridText.NextLine(data, ref position, out var line)) {
      if (line.StartsWith("$"u8))
        continue;

      line = line.TrimEnd(" \t"u8);
      if (line.Length % digits != 0) {
        if (!numbers.AllowsPartial || position < data.Length)
          throw new InvalidDataException($"A line of {line.Length} characters holds no whole number of numbers of {digits} digits.");

        line = line[..(line.Length / digits * digits)];
      }

      for (var at = 0; at < line.Length; at += digits) {
        var code = line.Slice(at, digits);
        if (isCount) {
          var times = _Packed(code);
          count = times is >= 1 and <= int.MaxValue ? (int)times : throw new InvalidDataException($"A run has {times} numbers.");
          isCount = false;
          continue;
        }

        if (at > 0 && count == 0 && numbers.IsAtRowStart)
          throw numbers.TooMany;

        if (code[0] == _REPEAT && count == 0) {
          isCount = true;
          continue;
        }

        numbers.Add(code[0] == _EMPTY ? double.NaN : _Packed(code), Math.Max(count, 1));
        count = 0;
      }
    }

    numbers.CheckEnd();
  }

  private static long _Packed(ReadOnlySpan<byte> code) {
    var number = 0L;
    foreach (var digit in code)
      number = digit is >= _ZERO and < _ZERO + _BASE ? number * _BASE + (digit - _ZERO) : throw new InvalidDataException($"The character {digit} is no base-90 digit.");

    return number;
  }

  /// <summary>Brings numbers from the order of the file into that of a picture, or back.</summary>
  private double[] _Turned(double[] numbers, bool toPicture) {
    if (this.Sense == -2)
      return numbers;

    var (isUpright, points) = (this._IsUpright, this._Points);
    var (fromRight, fromTop) = (Math.Abs(this.Sense) is 3 or 4, Math.Abs(this.Sense) is 2 or 3);
    var turned = new double[numbers.Length];
    for (var i = 0; i < turned.Length; ++i) {
      var (row, point) = (i / points, i % points);
      var (x, y) = isUpright ? (row, point) : (point, row);
      var at = (fromTop ? y : this.Height - 1 - y) * this.Width + (fromRight ? this.Width - 1 - x : x);
      if (toPicture)
        turned[at] = numbers[i];
      else
        turned[i] = numbers[at];
    }

    return turned;
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  /// <summary>Writes a grid. Every number reads back as itself.</summary>
  public static byte[] ToBytes(GxfGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (file.Sense is 0 or < -4 or > 4 || file.Digits is < 0 or > MostDigits)
      throw new ArgumentException("The sense or the number of digits is out of range.", nameof(file));
    if (!new[] { file.PointSeparation, file.RowSeparation, file.OriginX, file.OriginY, file.Rotation, file.Scale, file.Offset, file.MinimumNumber ?? 0, file.MaximumNumber ?? 0 }.All(double.IsFinite))
      throw new ArgumentException("A number of the header is not finite.", nameof(file));
    if (file.Dummy is { } word && !_IsWord(word))
      throw new ArgumentException("The number for a point without data is no single word.", nameof(file));
    if (file.OtherObjects.Count > 0 && !file.OtherObjects[0].StartsWith('#'))
      throw new ArgumentException("Other objects open with a label.", nameof(file));

    var text = new StringBuilder(checked(file.Numbers.Length * Math.Max(file.Digits, 4) + 1024));
    foreach (var comment in file.Comments)
      foreach (var piece in _Pieces(_Checked(comment), _LONGEST_LINE))
        text.Append(piece).Append('\n');

    void Put(string label, string data) {
      if (label.Length > 0)
        text.Append(label).Append('\n');
      var pieces = _Pieces(_Checked(data), _LONGEST_LINE - 1);
      if (pieces[^1].EndsWith('\\'))
        throw new ArgumentException("A backslash cannot end a line of the header.", nameof(file));
      text.AppendJoin("\\\n", pieces).Append('\n');
    }

    if (file.Title.Length > 0)
      Put("#TITLE", file.Title != file.Title.Trim() || file.Title[0] is '#' or '"' || file.Title[^1] == '\\' ? $"\"{file.Title}\"" : file.Title);
    Put("#POINTS", file._Points.ToString(CultureInfo.InvariantCulture));
    Put("#ROWS", file._Rows.ToString(CultureInfo.InvariantCulture));
    Put("#PTSEPARATION", DatumShiftPicture.Text(file.PointSeparation));
    Put("#RWSEPARATION", DatumShiftPicture.Text(file.RowSeparation));
    Put("#XORIGIN", DatumShiftPicture.Text(file.OriginX));
    Put("#YORIGIN", DatumShiftPicture.Text(file.OriginY));
    Put("#ROTATION", DatumShiftPicture.Text(file.Rotation));
    Put("#SENSE", file.Sense.ToString(CultureInfo.InvariantCulture));
    if (file.UnitLength is { } unit)
      Put("#UNIT_LENGTH", unit);
    if (file.MapProjection.Count > 3)
      throw new ArgumentException("A map projection has three lines at most.", nameof(file));
    for (var i = 0; i < file.MapProjection.Count; ++i)
      Put(i == 0 ? "#MAP_PROJECTION" : "", file.MapProjection[i]);
    if (file.MapDatumTransform is { } datum)
      Put("#MAP_DATUM_TRANSFORM", datum);
    if (file.Scale != 1 || file.Offset != 0 || file.ValueUnit != null || file.Digits > 0) {
      if (file.ValueUnit?.Contains('"') == true)
        throw new ArgumentException("The name of a unit may hold no quotes.", nameof(file));
      Put("#TRANSFORM", $"{DatumShiftPicture.Text(file.Scale)},{DatumShiftPicture.Text(file.Offset)}{(file.ValueUnit is { Length: > 0 } name ? $",\"{name}\"" : "")}");
    }

    if (file.MinimumNumber is { } minimum)
      Put("#ZMINIMUM", DatumShiftPicture.Text(minimum));
    if (file.MaximumNumber is { } maximum)
      Put("#ZMAXIMUM", DatumShiftPicture.Text(maximum));

    var dummy = file.Dummy ?? (file.Digits == 0 && file.Numbers.Any(double.IsNaN) ? _USUAL_DUMMY : null);
    if (dummy != null)
      Put("#DUMMY", dummy);
    foreach (var line in file.OtherObjects)
      text.Append(line.AsSpan().ContainsAny('\n', '\r') ? throw new ArgumentException("A line of another object holds a line end.", nameof(file)) : line).Append('\n');
    if (file.Digits > 0)
      Put("#GTYPE", file.Digits.ToString(CultureInfo.InvariantCulture));

    text.Append("#GRID\n");
    var numbers = file._Turned(file.Numbers, false);
    for (var i = 0; i < numbers.Length; i += file._Points)
      if (file.Digits == 0)
        _WritePlain(text, numbers.AsSpan(i, file._Points), dummy);
      else
        _WritePacked(text, numbers.AsSpan(i, file._Points), file.Digits);

    return new UTF8Encoding(false).GetBytes(text.ToString());
  }

  /// <summary>Whether a text can stand for a point without data.</summary>
  private static bool _IsWord(string text) => text.Length is > 0 and <= _LONGEST_LINE && text.All(static c => c is > ' ' and <= '~' and not (',' or '"' or '#' or '\\'));

  /// <summary>Refuses a line of the header that would be taken for something else.</summary>
  private static string _Checked(string line)
    => line.AsSpan().ContainsAny('\n', '\r') || string.IsNullOrWhiteSpace(line) || line[0] == '#'
      ? throw new ArgumentException($"\"{line}\" is no line of a GXF header.")
      : line;

  /// <summary>Cuts a line that is too long, but never so that a part could be taken for a label or an empty line.</summary>
  private static List<string> _Pieces(string line, int longest) {
    var pieces = new List<string>();
    while (line.Length > longest) {
      // After a comma where there is one, so that no field is broken.
      var cut = line.LastIndexOf(',', longest - 1) is > 0 and var comma ? comma + 1 : longest;
      while (cut > 0 && (line[cut] == '#' || char.IsLowSurrogate(line[cut]) || char.IsWhiteSpace(line[cut]) || char.IsWhiteSpace(line[cut - 1])))
        --cut;
      if (cut == 0)
        break;

      pieces.Add(line[..cut]);
      line = line[cut..];
    }

    pieces.Add(line);
    return pieces;
  }

  private static void _WritePlain(StringBuilder text, ReadOnlySpan<double> row, string? dummy) {
    var dummyNumber = dummy != null && ArcInfoAsciiGridHeader.TryNumber(Encoding.ASCII.GetBytes(dummy), out var stated, out _) ? stated : double.NaN;
    var used = 0;
    foreach (var number in row) {
      if (double.IsInfinity(number) || number == dummyNumber)
        throw new ArgumentException($"The number {number} is infinite or stands for no data.");

      var word = double.IsNaN(number) ? dummy! : DatumShiftPicture.Text(number);
      // GDAL takes every beginning of the dummy for it.
      if (!double.IsNaN(number) && dummy?.StartsWith(word, StringComparison.Ordinal) == true)
        word = word.IndexOf('E') is >= 0 and var exponent ? word.Insert(exponent, word.Contains('.') ? "0" : ".0") : word + (word.Contains('.') ? "0" : ".0");
      if (!double.IsNaN(number) && dummy?.StartsWith(word, StringComparison.Ordinal) == true)
        word = "+" + word;

      if (used > 0 && used + 1 + word.Length > _LONGEST_LINE) {
        text.Append('\n');
        used = 0;
      } else if (used > 0) {
        text.Append(' ');
        ++used;
      }

      text.Append(word);
      used += word.Length;
    }

    text.Append('\n');
  }

  private static void _WritePacked(StringBuilder text, ReadOnlySpan<double> row, int digits) {
    var largest = (long)Math.Pow(_BASE, digits) - 1;
    var room = _LONGEST_LINE / digits;
    var used = 0;
    var code = new char[digits];
    void Put(long? number, char fill) {
      if (used++ == room) {
        text.Append('\n');
        used = 1;
      }

      Array.Fill(code, fill);
      if (number is { } rest)
        for (var i = digits - 1; i >= 0; --i, rest /= _BASE)
          code[i] = (char)(_ZERO + rest % _BASE);

      text.Append(code);
    }

    for (var i = 0; i < row.Length;) {
      var number = row[i];
      if (!double.IsNaN(number) && (number < 0 || number > largest || number != Math.Floor(number)))
        throw new ArgumentException($"The number {number} is not a whole one of {digits} base-90 digits.");

      var run = 1;
      while (i + run < row.Length && run < largest && row[i + run].Equals(number))
        ++run;

      i += run;
      long? packed = double.IsNaN(number) ? null : (long)number;
      if (run > 3) {
        Put(null, (char)_REPEAT);
        Put(run, ' ');
        run = 1;
      }

      for (; run > 0; --run)
        Put(packed, (char)_EMPTY);
    }

    text.Append('\n');
  }

  private static void _CheckSize(GxfGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Numbers.Length)
      throw new ArgumentException($"The grid holds {file.Numbers.Length} numbers for {file.Width}x{file.Height} points.", nameof(file));
  }

  // ------------------------------------------------------------------------------------------
  // As a picture
  // ------------------------------------------------------------------------------------------

  private bool _IsDeep => this.Comments.Contains(_DEEP_REMARK);

  /// <summary>Draws the grid in grey, with points that hold no data transparent.</summary>
  public static RawImage ToRawImage(GxfGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    void Add(string name, string? text) {
      if (!string.IsNullOrEmpty(text))
        entries.Add((_PREFIX + name, text));
    }

    Add(nameof(Title), file.Title);
    Add(nameof(Comments), string.Join('\n', file.Comments));
    // The picture's columns and rows, whatever way the stored rows run.
    Add(nameof(PointSeparation), DatumShiftPicture.Text(file._IsUpright ? file.RowSeparation : file.PointSeparation));
    Add(nameof(RowSeparation), DatumShiftPicture.Text(file._IsUpright ? file.PointSeparation : file.RowSeparation));
    Add(nameof(OriginX), DatumShiftPicture.Text(file.OriginX));
    Add(nameof(OriginY), DatumShiftPicture.Text(file.OriginY));
    Add(nameof(Rotation), DatumShiftPicture.Text(file.Rotation));
    Add(nameof(UnitLength), file.UnitLength);
    Add(nameof(ValueUnit), file.ValueUnit);
    Add(nameof(MapProjection), string.Join('\n', file.MapProjection));
    Add(nameof(MapDatumTransform), file.MapDatumTransform);
    Add(nameof(OtherObjects), string.Join('\n', file.OtherObjects));
    return DatumShiftPicture.Draw(file.Width, file.Height, file.GetValues(), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a grid of whole plain numbers from a picture's grey samples.</summary>
  public static GxfGridFile FromRawImage(RawImage image) {
    var samples = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    string[] Lines(string name) => entries.TryGetValue(name, out var text)
      ? [.. text.ReplaceLineEndings("\n").Split('\n').Where(static l => !string.IsNullOrWhiteSpace(l))]
      : [];
    string? Line(string name) => Lines(name) is [var only] && only[0] != '#' && !only.EndsWith('\\') ? only : null;

    var comments = Lines(nameof(Comments)).Where(static c => c != _DEEP_REMARK && c[0] != '#').ToList();
    if (DatumShiftPicture.IsDeep(image) && !samples.Any(static v => v > byte.MaxValue))
      comments.Add(_DEEP_REMARK);

    var projection = Lines(nameof(MapProjection));
    var others = Lines(nameof(OtherObjects));
    return new() {
      Width = image.Width, Height = image.Height, Numbers = samples, Comments = comments, Title = Lines(nameof(Title)) is [var title] ? title : "",
      PointSeparation = DatumShiftPicture.Number(entries, nameof(PointSeparation)) ?? 1, RowSeparation = DatumShiftPicture.Number(entries, nameof(RowSeparation)) ?? 1,
      OriginX = DatumShiftPicture.Number(entries, nameof(OriginX)) ?? 0, OriginY = DatumShiftPicture.Number(entries, nameof(OriginY)) ?? 0,
      Rotation = DatumShiftPicture.Number(entries, nameof(Rotation)) ?? 0, UnitLength = Line(nameof(UnitLength)), MapDatumTransform = Line(nameof(MapDatumTransform)),
      ValueUnit = Line(nameof(ValueUnit)) is { } unit && !unit.Contains('"') ? unit : null,
      MapProjection = projection.Length <= 3 && projection.All(static l => l[0] != '#' && !l.EndsWith('\\')) ? projection : [],
      OtherObjects = others.Length > 0 && others[0].StartsWith("##", StringComparison.Ordinal) && others.All(static l => l[0] != '#' || l.StartsWith("##", StringComparison.Ordinal)) ? others : [],
    };
  }
}
