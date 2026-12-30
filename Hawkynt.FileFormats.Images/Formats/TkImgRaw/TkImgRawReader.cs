using System;
using System.IO;
using System.Text;

namespace FileFormat.TkImgRaw;

/// <summary>Reads TkImg RAW files.</summary>
/// <remarks>Converted from TkImg's <c>raw/raw.c</c> (<c>readHeaderLine</c>, <c>readHeader</c>); see THIRD-PARTY-NOTICE.TkImg.txt.</remarks>
public static class TkImgRawReader {

  /// <summary>How long a header line may be, its <c>\n</c> included (TkImg's <c>HEADLEN</c>).</summary>
  internal const int LineLength = 20;

  /// <summary>How many lines the header has.</summary>
  internal const int LineCount = 7;

  internal const string Magic = "RAW";

  internal static readonly string[] Names = ["Magic=", "Width=", "Height=", "NumChan=", "ByteOrder=", "ScanOrder=", "PixelType="];

  internal static readonly string[] PixelTypeNames = ["double", "float", "int", "short", "byte"];

  public static TkImgRawFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TkImg RAW file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TkImgRawFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TkImgRawFile FromBytes(byte[] data) => FromSpan(data);

  public static TkImgRawFile FromSpan(ReadOnlySpan<byte> data) {
    var header = ReadHeader(data, out var error);
    if (header == null)
      throw new InvalidDataException(error);

    var (width, height, channels, isBigEndian, isBottomUp, type, headerLength) = header.Value;
    var length = (long)width * height * channels * TkImgRawFile.BytesPerSample(type);
    if (length > Array.MaxLength)
      throw new InvalidDataException($"A TkImg RAW file of {width} x {height} pixels is too large to read.");
    if (data.Length - headerLength < length)
      throw new InvalidDataException($"The TkImg RAW file holds {data.Length - headerLength} bytes of samples where {width} x {height} x {channels} {PixelTypeNames[(int)type]} samples need {length}.");

    return new() {
      Width = width,
      Height = height,
      Channels = channels,
      PixelType = type,
      IsBigEndian = isBigEndian,
      IsBottomUp = isBottomUp,
      Samples = data.Slice(headerLength, (int)length).ToArray(),
    };
  }

  /// <summary>Whether these bytes open with the first header line.</summary>
  internal static bool? Claims(ReadOnlySpan<byte> data) {
    var magic = "Magic=RAW"u8;
    if (data.Length < magic.Length)
      return null;
    if (!data.StartsWith(magic))
      return false;

    return ReadHeader(data, out _) != null ? true : data.IndexOf((byte)'\n') < 0 ? null : false;
  }

  /// <summary>Reads the seven lines, or says what is wrong with them.</summary>
  internal static (int Width, int Height, int Channels, bool IsBigEndian, bool IsBottomUp, TkImgRawPixelType Type, int Length)? ReadHeader(ReadOnlySpan<byte> data, out string error) {
    var values = new string[LineCount];
    var at = 0;
    for (var line = 0; line < LineCount; ++line) {
      // Like readHeaderLine: up to 19 characters, then the end of the line.
      var end = data[at..Math.Min(data.Length, at + LineLength)].IndexOf((byte)'\n');
      if (end < 0) {
        error = $"TkImg RAW header line {line + 1} is missing or longer than {LineLength - 1} characters.";
        return null;
      }

      var text = Encoding.Latin1.GetString(data.Slice(at, end));
      at += end + 1;
      if (!text.StartsWith(Names[line], StringComparison.Ordinal)) {
        error = $"TkImg RAW header line {line + 1} does not start with {Names[line]}.";
        return null;
      }

      values[line] = text[Names[line].Length..];
    }

    error = string.Empty;
    if (_Word(values[0]) != Magic)
      error = "The TkImg RAW magic must be RAW.";
    var width = _Number(values[1]);
    var height = _Number(values[2]);
    var channels = _Number(values[3]);
    var byteOrder = _Word(values[4]);
    var scanOrder = _Word(values[5]);
    var type = Array.IndexOf(PixelTypeNames, _Word(values[6]));
    if (width is null or < 1 || height is null or < 1)
      error = "A TkImg RAW file needs a width and a height of at least 1.";
    else if (channels is null or < 1 or > 4)
      error = "A TkImg RAW file has 1, 2, 3 or 4 channels.";
    else if (byteOrder is not ("Intel" or "Motorola"))
      error = "The TkImg RAW byte order must be Intel or Motorola.";
    else if (scanOrder is not ("TopDown" or "BottomUp"))
      error = "The TkImg RAW scan order must be TopDown or BottomUp.";
    else if (type < 0)
      error = "The TkImg RAW pixel type must be double, float, int, short or byte.";

    if (error.Length > 0)
      return null;

    return (width!.Value, height!.Value, channels!.Value, byteOrder == "Motorola", scanOrder == "BottomUp", (TkImgRawPixelType)type, at);
  }

  /// <summary>What <c>%s</c> takes: blanks skipped, then everything up to the next blank.</summary>
  private static string _Word(string text) {
    var start = 0;
    while (start < text.Length && char.IsWhiteSpace(text[start]))
      ++start;

    var end = start;
    while (end < text.Length && !char.IsWhiteSpace(text[end]))
      ++end;

    return text[start..end];
  }

  /// <summary>What <c>%d</c> takes: blanks skipped, a sign, then digits as far as they go; <c>null</c> without any.</summary>
  private static int? _Number(string text) {
    var at = 0;
    while (at < text.Length && char.IsWhiteSpace(text[at]))
      ++at;

    var negative = false;
    if (at < text.Length && text[at] is '+' or '-')
      negative = text[at++] == '-';

    long value = 0;
    var digits = 0;
    for (; at < text.Length && char.IsAsciiDigit(text[at]); ++at, ++digits)
      value = Math.Min(value * 10 + (text[at] - '0'), (long)int.MaxValue + 1);

    if (digits == 0)
      return null;

    value = negative ? -value : value;
    return value is > int.MaxValue or < int.MinValue ? null : (int)value;
  }
}
