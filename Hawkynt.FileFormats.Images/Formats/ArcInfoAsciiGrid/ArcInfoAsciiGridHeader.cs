using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.ArcInfoAsciiGrid;

/// <summary>The keywords a grid opens with, and the numbers in it.</summary>
internal static class ArcInfoAsciiGridHeader {

  /// <summary>The longest run of characters taken for a number, as in GDAL.</summary>
  private const int _LONGEST_NUMBER = 498;

  /// <summary>The keywords a file may start with, in GDAL's list; <c>NODATA_value</c> never comes first.</summary>
  private static readonly string[] _StartKeywords = ["ncols", "nrows", "xllcorner", "yllcorner", "xllcenter", "yllcenter", "dx", "dy", "cellsize"];

  /// <summary>Whether text opens with a header keyword followed by a number.</summary>
  public static bool IsStart(ReadOnlySpan<byte> data) {
    var at = 0;
    var keyword = NextToken(data, ref at);
    if (keyword.Length == 0 || keyword[0] != data[0])
      return false;

    foreach (var candidate in _StartKeywords)
      if (Is(keyword, candidate))
        return NextToken(data, ref at) is { Length: > 0 } value && (char.IsAsciiDigit((char)value[0]) || value[0] is (byte)'-' or (byte)'+' or (byte)'.' or (byte)',');

    return false;
  }

  /// <summary>The next run of anything but white space; empty at the end. Control characters count as white space.</summary>
  public static ReadOnlySpan<byte> NextToken(ReadOnlySpan<byte> data, ref int position) {
    while (position < data.Length && data[position] <= ' ')
      ++position;

    var start = position;
    while (position < data.Length && data[position] > ' ')
      ++position;

    return data[start..position];
  }

  /// <summary>Whether a token is this word, in any case.</summary>
  public static bool Is(ReadOnlySpan<byte> token, string word) => Ascii.EqualsIgnoreCase(token, word);

  /// <summary>Whether a token is a cell or marker written as a word rather than a keyword.</summary>
  /// <remarks><c>null</c> comes from D12 software and means no data.</remarks>
  public static bool IsWordValue(ReadOnlySpan<byte> token) => Is(token, "nan") || Is(token, "null") || Is(token, "inf") || Is(token, "infinity");

  /// <summary>Reads a number, with a decimal point or a decimal comma.</summary>
  /// <param name="token">The text.</param>
  /// <param name="value">The number, or NaN for <c>nan</c> and <c>null</c>.</param>
  /// <param name="isFraction">Whether it is written as a fraction: with a point, a comma or an exponent.</param>
  public static bool TryNumber(ReadOnlySpan<byte> token, out double value, out bool isFraction) {
    value = 0;
    isFraction = false;
    if (token.Length is 0 or > _LONGEST_NUMBER)
      return false;

    var negative = token[0] == '-';
    var digits = negative || token[0] == '+' ? token[1..] : token;
    if (digits.Length is > 0 and <= 15) {
      long whole = 0;
      var i = 0;
      for (; i < digits.Length && char.IsAsciiDigit((char)digits[i]); ++i)
        whole = whole * 10 + (digits[i] - '0');

      if (i == digits.Length) {
        value = negative ? -whole : whole;
        return true;
      }
    }

    if (Is(digits, "nan") || Is(token, "null")) {
      value = double.NaN;
      return true;
    }

    if (Is(digits, "inf") || Is(digits, "infinity")) {
      value = negative ? double.NegativeInfinity : double.PositiveInfinity;
      return true;
    }

    // What Microsoft's runtime printed for numbers that are none: 1.#QNAN, -1.#IND, 1.#INF.
    if (digits.StartsWith("1.#"u8)) {
      isFraction = true;
      value = !digits.StartsWith("1.#INF"u8) ? double.NaN : negative ? double.NegativeInfinity : double.PositiveInfinity;
      return true;
    }

    Span<byte> text = stackalloc byte[token.Length];
    for (var i = 0; i < token.Length; ++i) {
      var c = token[i];
      if (!char.IsAsciiDigit((char)c) && c is not ((byte)'-' or (byte)'+' or (byte)'.' or (byte)',' or (byte)'e' or (byte)'E'))
        return false;

      isFraction |= c is (byte)'.' or (byte)',' or (byte)'e' or (byte)'E';
      text[i] = c == ',' ? (byte)'.' : c;
    }

    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
  }

  /// <summary>Reads the header and leaves <paramref name="position"/> at the first cell.</summary>
  /// <remarks>
  /// The keywords come in any order and any case, and the first of two alike counts. Lines that open with
  /// some other word are skipped, as GDAL skips them.
  /// </remarks>
  public static ArcInfoAsciiGridFile Parse(ReadOnlySpan<byte> data, out int position) {
    var values = new Dictionary<string, (double Value, bool IsFraction)>(StringComparer.OrdinalIgnoreCase);
    position = 0;
    while (true) {
      var next = position;
      var keyword = NextToken(data, ref next);
      if (keyword.Length == 0 || !char.IsAsciiLetter((char)keyword[0]) || IsWordValue(keyword))
        break;

      position = next;
      var isKnown = Is(keyword, "NODATA_value");
      foreach (var candidate in _StartKeywords)
        isKnown |= Is(keyword, candidate);

      if (!isKnown) {
        while (position < data.Length && data[position] is not ((byte)'\n' or (byte)'\r'))
          ++position;

        continue;
      }

      var name = Encoding.ASCII.GetString(keyword);
      if (!TryNumber(NextToken(data, ref position), out var value, out var isFraction))
        throw new InvalidDataException($"The header's {name} is not followed by a number.");

      values.TryAdd(name, (value, isFraction));
    }

    double? Number(string name) {
      if (!values.TryGetValue(name, out var entry))
        return null;

      return double.IsFinite(entry.Value) ? entry.Value : throw new InvalidDataException($"The header's {name} is not a finite number.");
    }

    int Count(string name) => Number(name) switch {
      null => throw new InvalidDataException($"The header has no {name}."),
      >= 1 and <= int.MaxValue and var count when count == Math.Floor(count) => (int)count,
      var count => throw new InvalidDataException(FormattableString.Invariant($"The header's {name} is {count}, not a count of cells.")),
    };

    var width = Count("ncols");
    var height = Count("nrows");
    var size = Number("cellsize");
    var cellWidth = size ?? Number("dx") ?? throw new InvalidDataException("The header has neither cellsize nor dx.");
    var cellHeight = size ?? Number("dy") ?? throw new InvalidDataException("The header has neither cellsize nor dy.");
    if (cellWidth <= 0 || cellHeight <= 0)
      throw new InvalidDataException("The header's cell size is not positive.");

    var xCorner = Number("xllcorner");
    var yCorner = Number("yllcorner");
    double? noData = values.TryGetValue("NODATA_value", out var marker) ? marker.Value : null;
    return new() {
      Width = width,
      Height = height,
      LowerLeftX = xCorner ?? Number("xllcenter"),
      LowerLeftY = yCorner ?? Number("yllcenter"),
      IsXCenter = xCorner == null && values.ContainsKey("xllcenter"),
      IsYCenter = yCorner == null && values.ContainsKey("yllcenter"),
      CellWidth = cellWidth,
      CellHeight = cellHeight,
      NoData = noData,
      IsFloatingPoint = marker.IsFraction || noData is not (null or >= int.MinValue and <= int.MaxValue),
    };
  }

  /// <summary>The header of a grid, keyword by keyword in the usual order.</summary>
  public static IEnumerable<(string Keyword, string Value)> Describe(ArcInfoAsciiGridFile file) {
    yield return ("ncols", file.Width.ToString(CultureInfo.InvariantCulture));
    yield return ("nrows", file.Height.ToString(CultureInfo.InvariantCulture));
    if (file.LowerLeftX is { } x)
      yield return (file.IsXCenter ? "xllcenter" : "xllcorner", Text(x));
    if (file.LowerLeftY is { } y)
      yield return (file.IsYCenter ? "yllcenter" : "yllcorner", Text(y));

    if (file.CellWidth == file.CellHeight)
      yield return ("cellsize", Text(file.CellWidth));
    else {
      yield return ("dx", Text(file.CellWidth));
      yield return ("dy", Text(file.CellHeight));
    }

    if (file.NoData is { } noData)
      yield return ("NODATA_value", Text(noData));
  }

  /// <summary>The shortest text that reads back as the same number.</summary>
  public static string Text(double value)
    => double.IsNaN(value) ? "nan"
      : double.IsInfinity(value) ? value > 0 ? "inf" : "-inf"
      : Math.Abs(value) < 1e18 && value == Math.Floor(value) ? ((long)value).ToString(CultureInfo.InvariantCulture)
      : value.ToString("R", CultureInfo.InvariantCulture);
}
