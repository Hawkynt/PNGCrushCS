using System;
using System.Text;

namespace FileFormat.ExchangeGrid;

/// <summary>The lines of a grid written as text.</summary>
internal static class GridText {

  /// <summary>The next line without its end, or <c>false</c> at the end of the data.</summary>
  public static bool NextLine(ReadOnlySpan<byte> data, ref int position, out ReadOnlySpan<byte> line) {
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

  /// <summary>Whether data ends with a whole line.</summary>
  public static bool EndsWithLine(ReadOnlySpan<byte> data) => data.Length > 0 && data[^1] is (byte)'\n' or (byte)'\r';

  /// <summary>Whether a line holds nothing but white space.</summary>
  public static bool IsBlank(ReadOnlySpan<byte> line) => !line.ContainsAnyExceptInRange((byte)0, (byte)' ');

  /// <summary>Text as UTF-8, and as Latin-1 where that fails.</summary>
  public static string Decode(ReadOnlySpan<byte> data) {
    try {
      return new UTF8Encoding(false, true).GetString(data);
    } catch (DecoderFallbackException) {
      return Encoding.Latin1.GetString(data);
    }
  }
}
