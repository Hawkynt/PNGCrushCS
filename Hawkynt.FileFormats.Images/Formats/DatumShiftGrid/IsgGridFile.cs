using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>A geoid model of the International Service for the Geoid (.isg), as text: versions 1.0, 1.01 and 2.0.</summary>
/// <remarks>Built from the three ISG format descriptions and GDAL's <c>aaigriddataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatDetectionPriority(50)]
public sealed class IsgGridFile :
    IImageFormatReader<IsgGridFile>, IImageToRawImage<IsgGridFile>,
    IImageFromRawImage<IsgGridFile>, IImageFormatWriter<IsgGridFile>,
    IImageInfoReader<IsgGridFile> {

  private const string _PREFIX = "ISG.";

  /// <summary>How far into a file the start of the header is looked for when a file is recognised.</summary>
  private const int _SEARCH_LENGTH = 1 << 16;

  private static ReadOnlySpan<byte> _Begin => "begin_of_head"u8;
  private static ReadOnlySpan<byte> _End => "end_of_head"u8;

  static string IImageFormatMetadata<IsgGridFile>.PrimaryExtension => ".isg";
  static string[] IImageFormatMetadata<IsgGridFile>.FileExtensions => [".isg"];
  static IsgGridFile IImageFormatReader<IsgGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<IsgGridFile>.ToBytes(IsgGridFile file) => ToBytes(file);

  /// <summary>How many columns the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has.</summary>
  public int Height { get; init; }

  /// <summary>The text before the header: licence, citation and the like.</summary>
  public string Comment { get; init; } = "";

  /// <summary>The header's lines without the two that enclose it, or empty to have one made.</summary>
  public string Header { get; init; } = "";

  /// <summary>The values, highest row first, from west to east, with not-a-number for nodes without data.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Whether a file holds the line that opens the header; text that may yet come to it leaves the extension to decide.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var start = header[..Math.Min(header.Length, _SEARCH_LENGTH)];
    if (_LineStarting(start, _Begin, 0) >= 0)
      return true;

    foreach (var b in start)
      if (b < ' ' && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f'))
        return false;

    return null;
  }

  /// <summary>Where a line starts with a word, or -1.</summary>
  private static int _LineStarting(ReadOnlySpan<byte> data, ReadOnlySpan<byte> word, int from) {
    while (data[from..].IndexOf(word) is var found and >= 0) {
      from += found;
      if (from == 0 || data[from - 1] is (byte)'\n' or (byte)'\r')
        return from;

      from += word.Length;
    }

    return -1;
  }

  /// <summary>Where the line after this position ends; a line that is cut ends with the data.</summary>
  private static int _LineEnd(ReadOnlySpan<byte> data, int from) {
    var length = data[from..].IndexOfAny((byte)'\n', (byte)'\r');
    return length < 0 ? data.Length : from + length;
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static IsgGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static IsgGridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the values so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var grid = _Read(header, true);
      return DatumShiftPicture.Describe(grid.Width, grid.Height, grid.Values, 1);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static IsgGridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    var begin = _LineStarting(data, _Begin, 0);
    if (begin < 0)
      throw new InvalidDataException("Not an ISG grid: no line starts with begin_of_head.");

    var first = _LineEnd(data, begin);
    var end = _LineStarting(data, _End, first);
    if (end < 0)
      throw new InvalidDataException("The ISG header does not end.");

    var text = _Text(data[first..end]).Trim('\n');
    var header = IsgGridHeader.Parse(text);
    var position = _LineEnd(data, end);

    // Every value but the last takes a character and a separator, which bounds what the header can claim.
    var count = (long)header.Columns * header.Rows;
    var possible = (data.Length - position + 1L) / 2;
    if (count > possible && !allowPartial)
      throw new InvalidDataException($"The header states {header.Columns}x{header.Rows} nodes, more than the {data.Length - position} bytes after it can hold.");

    var values = new double[(int)Math.Min(count, possible)];
    for (var i = 0; i < values.Length; ++i) {
      var token = _NextNumber(data, ref position);
      if (token.Length == 0 || allowPartial && position == data.Length && count > i + 1) {
        if (!allowPartial)
          throw new InvalidDataException($"The grid ends after {i} of {count} values.");

        Array.Resize(ref values, i);
        break;
      }

      if (!ArcInfoAsciiGridHeader.TryNumber(token, out var value, out _) || double.IsInfinity(value))
        throw new InvalidDataException($"Value {i % header.Columns} of row {i / header.Columns} is not a number.");

      values[i] = value == header.NoData ? double.NaN : value;
    }

    if (!allowPartial) {
      if (ArcInfoAsciiGridHeader.NextToken(data, ref position).Length != 0)
        throw new InvalidDataException($"More values follow the {header.Columns}x{header.Rows} nodes the header states.");

      header.Reorder(values);
    }

    return new() { Width = header.Columns, Height = header.Rows, Comment = _Text(data[..begin]), Header = text, Values = values };
  }

  /// <summary>The next number; where wide ones leave no blank between them, a sign starts the next.</summary>
  private static ReadOnlySpan<byte> _NextNumber(ReadOnlySpan<byte> data, ref int position) {
    var token = ArcInfoAsciiGridHeader.NextToken(data, ref position);
    for (var i = 1; i < token.Length; ++i)
      if (token[i] is (byte)'-' or (byte)'+' && token[i - 1] is >= (byte)'0' and <= (byte)'9') {
        position -= token.Length - i;
        return token[..i];
      }

    return token;
  }

  /// <summary>Text with plain line ends; files hold UTF-8, and Latin-1 where that fails.</summary>
  private static string _Text(ReadOnlySpan<byte> data) {
    string text;
    try {
      text = new UTF8Encoding(false, true).GetString(data);
    } catch (DecoderFallbackException) {
      text = Encoding.Latin1.GetString(data);
    }

    return _PlainLines(text);
  }

  private static string _PlainLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

  /// <summary>Whether a text would open or close the header by itself.</summary>
  private static bool _HoldsFence(string text) => text.Split('\n').Any(static l => l.StartsWith("begin_of_head", StringComparison.Ordinal) || l.StartsWith("end_of_head", StringComparison.Ordinal));

  /// <summary>Writes a grid as UTF-8. Every number reads back as itself.</summary>
  public static byte[] ToBytes(IsgGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var comment = _PlainLines(file.Comment);
    var text = file.Header.Length == 0 ? IsgGridHeader.Make(file.Width, file.Height, null) : _PlainLines(file.Header).Trim('\n');
    if (_HoldsFence(comment) || _HoldsFence(text))
      throw new ArgumentException("Neither comment nor header of an ISG grid may hold the lines that enclose the header.", nameof(file));

    IsgGridHeader header;
    try {
      header = IsgGridHeader.Parse(text);
    } catch (InvalidDataException e) {
      throw new ArgumentException(e.Message, nameof(file), e);
    }

    if (header.Columns != file.Width || header.Rows != file.Height)
      throw new ArgumentException($"The header states {header.Columns}x{header.Rows} nodes for a grid of {file.Width}x{file.Height}.", nameof(file));
    if (!header.Holds(file.Values))
      throw new ArgumentException("The grid has an infinite value, one that the header's nodata claims, or a node without data although the header names no nodata.", nameof(file));

    var values = (double[])file.Values.Clone();
    header.Reorder(values);

    const string line = " ================================================\n";
    var result = new StringBuilder(checked(values.Length * 11 + comment.Length + text.Length + 256));
    result.Append(comment);
    if (comment.Length > 0 && comment[^1] != '\n')
      result.Append('\n');

    result.Append("begin_of_head").Append(line).Append(text).Append("\nend_of_head ==").Append(line.AsSpan(1));
    for (var i = 0; i < values.Length; ++i)
      _Append(result, double.IsNaN(values[i]) ? header.NoData!.Value : values[i]).Append(i % file.Width == file.Width - 1 ? '\n' : ' ');

    return new UTF8Encoding(false).GetBytes(result.ToString());
  }

  /// <summary>Adds a number in the four decimals the format asks for, or in as many as it needs.</summary>
  private static StringBuilder _Append(StringBuilder text, double value) {
    Span<char> usual = stackalloc char[24];
    return value.TryFormat(usual, out var length, "F4", CultureInfo.InvariantCulture) && double.Parse(usual[..length], CultureInfo.InvariantCulture) == value
      ? text.Append(' ', Math.Max(10 - length, 0)).Append(usual[..length])
      : text.Append(DatumShiftPicture.Text(value));
  }

  private static void _CheckSize(IsgGridFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The grid holds {file.Values.Length} values for {file.Width}x{file.Height} nodes.", nameof(file));
  }

  /// <summary>The outermost south-western node and the distances between nodes in degrees, or <c>null</c> where the header states none.</summary>
  public (double South, double West, double LatitudeStep, double LongitudeStep)? GetPlace() => this.Header.Length == 0 ? null : IsgGridHeader.Parse(_PlainLines(this.Header)).Place();

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(IsgGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    if (file.Comment.Length > 0)
      entries.Add((_PREFIX + nameof(Comment), file.Comment));
    if (file.Header.Length > 0)
      entries.Add((_PREFIX + nameof(Header), file.Header));
    if (file.GetPlace() is { } place)
      entries.AddRange([
        (_PREFIX + "South", DatumShiftPicture.Text(place.South)), (_PREFIX + "West", DatumShiftPicture.Text(place.West)),
        (_PREFIX + "LatitudeStep", DatumShiftPicture.Text(place.LatitudeStep)), (_PREFIX + "LongitudeStep", DatumShiftPicture.Text(place.LongitudeStep)),
      ]);

    return DatumShiftPicture.Draw(file.Width, file.Height, file.Values, entries);
  }

  /// <summary>Makes a grid from a picture's grey samples.</summary>
  public static IsgGridFile FromRawImage(RawImage image) {
    var values = DatumShiftPicture.Take(image);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var comment = _PlainLines(entries.GetValueOrDefault(nameof(Comment), ""));
    var text = _PlainLines(entries.GetValueOrDefault(nameof(Header), "")).Trim('\n');
    return new() {
      Width = image.Width, Height = image.Height, Values = values, Comment = _HoldsFence(comment) ? "" : comment,
      Header = !_HoldsFence(text) && IsgGridHeader.TryParse(text) is { } header && header.Columns == image.Width && header.Rows == image.Height && header.Holds(values)
        ? text
        : IsgGridHeader.Make(image.Width, image.Height, _HoldsFence(text) ? null : text),
    };
  }
}
