using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.PcBoard;

/// <summary>Reads display files of PCBoard.</summary>
public static class PcBoardReader {

  internal const byte At = (byte)'@';
  internal const byte Escape = 0x1B;
  internal const byte Tab = 0x09;
  internal const byte LineFeed = 0x0A;
  internal const byte CarriageReturn = 0x0D;
  internal const byte EndOfFile = 0x1A;

  /// <summary>Light grey on black, the colours at the start.</summary>
  internal const byte DefaultAttribute = 0x07;

  private const int _ColorCodeLength = 4;
  private const int _TabWidth = 8;

  /// <summary>The longest text between two @ that is a code.</summary>
  private const int _MaxCodeLength = 16;

  public static PcBoardFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PCBoard file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PcBoardFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PcBoardFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PcBoardFile FromSpan(ReadOnlySpan<byte> data) {
    var sauce = SauceRecord.Detach(data, out var content);
    if (!IsPcBoard(content))
      throw new InvalidDataException("PCBoard: this is not text with @X codes for colours.");

    var columns = SauceRecord.ColumnsOfText(sauce, PcBoardFile.Name);
    var canvas = _Draw(_Text(content), columns);
    return new() {
      ColumnCount = columns,
      Cells = MemoryMarshal.AsBytes(canvas.ToCells(new((byte)' ', DefaultAttribute)).AsSpan()).ToArray(),
      Sauce = sauce,
    };
  }

  /// <summary>Whether data looks like text with colour codes and is not ANSI.</summary>
  internal static bool IsPcBoard(ReadOnlySpan<byte> content) {
    var text = _Text(content);
    if (text.IndexOf([Escape, (byte)'[']) >= 0)
      return false;

    // A file that begins with a colour is one, whatever characters follow.
    var start = text.TrimStart([CarriageReturn, LineFeed]);
    if (start.StartsWith("@CLS@"u8))
      start = start["@CLS@".Length..];
    if (ReadColor(start) != null)
      return true;

    var (found, controls) = (false, 0);
    for (var i = 0; i < text.Length; ++i) {
      if (text[i] < ' ' && text[i] is not (Tab or LineFeed or CarriageReturn))
        ++controls;

      found = found || ReadColor(text[i..]) != null;
    }

    return found && controls * 16L <= text.Length;
  }

  /// <summary>The attribute an @X code at the start of a text sets, or null if there is none.</summary>
  internal static byte? ReadColor(ReadOnlySpan<byte> text)
    => text is [At, (byte)'X', var ground, var letter, ..] && char.IsAsciiHexDigit((char)ground) && char.IsAsciiHexDigit((char)letter)
      ? (byte)(Convert.ToInt32(((char)ground).ToString(), 16) << 4 | Convert.ToInt32(((char)letter).ToString(), 16))
      : null;

  private static ReadOnlySpan<byte> _Text(ReadOnlySpan<byte> content) {
    var end = content.IndexOf(EndOfFile);
    return end < 0 ? content : content[..end];
  }

  private static TextCanvas<Cell> _Draw(ReadOnlySpan<byte> text, int columns) {
    TextCanvas<Cell> canvas = new(columns, TextScreenPainter.MaxCells, PcBoardFile.Name);
    var attribute = DefaultAttribute;
    for (var i = 0; i < text.Length; ++i)
      switch (text[i]) {
        case CarriageReturn:
          break;
        case LineFeed:
          canvas.NextRow();
          break;
        case Tab:
          canvas.Advance(_TabWidth - canvas.Column % _TabWidth);
          break;
        case At when ReadColor(text[i..]) is { } color:
          attribute = color;
          i += _ColorCodeLength - 1;
          break;
        case At when _FindCode(text[(i + 1)..]) is { Length: > 0 } code && _Execute(code, canvas, attribute, columns):
          i += code.Length + 1;
          break;
        default:
          canvas.Put(new(text[i], attribute));
          break;
      }

    return canvas;
  }

  /// <summary>What stands up to the next @, or nothing if that is too far away.</summary>
  private static string _FindCode(ReadOnlySpan<byte> text) {
    var end = text[..Math.Min(text.Length, _MaxCodeLength + 1)].IndexOf(At);
    return end <= 0 ? "" : Encoding.Latin1.GetString(text[..end]);
  }

  /// <summary>Does what a code says; false if it is none that can be done without a caller.</summary>
  private static bool _Execute(string code, TextCanvas<Cell> canvas, byte attribute, int columns) {
    var colon = code.IndexOf(':');
    var name = colon < 0 ? code : code[..colon];
    int? number = null;
    if (colon >= 0) {
      if (!int.TryParse(code.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        return false;

      number = value;
    }

    Cell blank = new((byte)' ', attribute);
    switch (name, number) {
      case ("CLS", null):
        canvas.Clear();
        return true;
      case ("CLREOL", null):
        canvas.FillRow(blank);
        return true;
      case ("POS", { } position):
        for (var count = Math.Min(position, columns) - 1 - canvas.Column; count > 0; --count)
          canvas.Put(blank);

        return true;
      case ("DELAY", not null):
      case ("AUTOMORE" or "BEEP" or "HANGUP" or "MORE" or "PAUSE" or "POFF" or "PON" or "QOFF" or "QON" or "WAIT", null):
        return true;
      default:
        return false;
    }
  }

  /// <summary>Character and attribute, as they follow each other in the memory of the screen.</summary>
  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  private readonly record struct Cell(byte Character, byte Attribute);
}
