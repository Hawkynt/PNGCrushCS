using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.FigletFont;

/// <summary>Reads fonts of FIGlet and TOIlet, also packed ones. See SPEC.md.</summary>
public static class FigletFontReader {

  /// <summary>The most bytes a packed font may unpack to; the largest known has 2.7 million.</summary>
  private const int _MaxUnpacked = 1 << 26;

  private static readonly UTF8Encoding _strictUtf8 = new(false, true);

  public static FigletFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("FIGlet font not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static FigletFontFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static FigletFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static FigletFontFile FromSpan(ReadOnlySpan<byte> data) {
    var bytes = _Unpack(data, _MaxUnpacked) ?? data.ToArray();
    if (!FigletHeader.IsSignature(bytes))
      throw new InvalidDataException($"{FigletFontFile.FormatName}: the file does not start as one.");

    try {
      return _Read(_strictUtf8.GetString(bytes), FigletEncoding.Utf8);
    } catch (DecoderFallbackException) {
      var file = _Read(Encoding.Latin1.GetString(bytes), FigletEncoding.Latin1);
      return _IsDrawnWithBlocks(file) ? _Read(_FromCp437(bytes), FigletEncoding.Cp437) : file;
    }
  }

  /// <summary>Whether a file, or what is packed in it, starts as a font.</summary>
  internal static bool HasSignature(ReadOnlySpan<byte> header) {
    if (FigletHeader.IsSignature(header))
      return true;

    try {
      return FigletHeader.IsSignature(_UnpackStart(header));
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static bool _IsZip(ReadOnlySpan<byte> data) => data.StartsWith("PK\u0003\u0004"u8);

  private static bool _IsGzip(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B, 8]);

  /// <summary>The first bytes of what is packed, without the directory at the end of the archive.</summary>
  private static byte[] _UnpackStart(ReadOnlySpan<byte> header) {
    if (_IsGzip(header)) {
      using var gzip = new GZipStream(new MemoryStream(header.ToArray()), CompressionMode.Decompress);
      return _ReadUpTo(gzip, FigletHeader.SignatureLength);
    }

    const int fixedSize = 30;
    if (!_IsZip(header) || header.Length < fixedSize)
      return [];

    var start = fixedSize + (header[26] | header[27] << 8) + (header[28] | header[29] << 8);
    if (start >= header.Length)
      return [];

    var packed = header[start..].ToArray();
    if (header[8] == 0)
      return packed;
    if (header[8] != 8)
      return [];

    using var deflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
    return _ReadUpTo(deflate, FigletHeader.SignatureLength);
  }

  /// <summary>What an archive has first, or null if the file is none.</summary>
  private static byte[]? _Unpack(ReadOnlySpan<byte> data, int limit) {
    if (!_IsZip(data) && !_IsGzip(data))
      return null;

    if (!HasSignature(data))
      throw new InvalidDataException($"{FigletFontFile.FormatName}: an archive that does not start with a font.");

    using var source = new MemoryStream(data.ToArray());
    byte[] result;
    if (_IsGzip(data)) {
      using var gzip = new GZipStream(source, CompressionMode.Decompress);
      result = _ReadUpTo(gzip, limit + 1);
    } else {
      using var archive = new ZipArchive(source, ZipArchiveMode.Read);
      if (archive.Entries.Count == 0)
        throw new InvalidDataException($"{FigletFontFile.FormatName}: an empty archive.");

      using var entry = archive.Entries[0].Open();
      result = _ReadUpTo(entry, limit + 1);
    }

    return result.Length <= limit ? result : throw new InvalidDataException($"{FigletFontFile.FormatName}: the packed font has more than {limit} bytes.");
  }

  private static byte[] _ReadUpTo(Stream stream, int limit) {
    using var result = new MemoryStream();
    var buffer = new byte[Math.Min(limit, 1 << 16)];
    while (result.Length < limit && stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - result.Length)) is > 0 and var read)
      result.Write(buffer, 0, read);

    return result.ToArray();
  }

  /// <summary>Whether the letters are made of the blocks and shades of code page 437, which in Latin-1 are signs nobody draws with.</summary>
  private static bool _IsDrawnWithBlocks(FigletFontFile file) {
    Dictionary<char, int> counts = [];
    foreach (var character in file.Letters.SelectMany(static l => l.Rows).SelectMany(static r => r).Where(static c => c >= 0x80))
      counts[character] = counts.GetValueOrDefault(character) + 1;

    return counts.Count > 0 && counts.MaxBy(static c => c.Value) is { Value: > FigletLetter.RequiredCount, Key: '\u00B0' or '\u00B1' or '\u00B2' or >= '\u00DB' and <= '\u00DF' };
  }

  /// <summary>Text of code page 437 whose control characters stay what they are.</summary>
  private static string _FromCp437(byte[] bytes) => string.Create(bytes.Length, bytes, static (text, bytes) => {
    for (var i = 0; i < text.Length; ++i)
      text[i] = bytes[i] < 0x80 ? (char)bytes[i] : Cp437.ToUnicode[bytes[i]];
  });

  private static FigletFontFile _Read(string text, FigletEncoding encoding) {
    var (lines, lineEnd, isLastEnded) = _Split(text);
    var header = FigletHeader.Parse(lines[0]);
    if (header.CommentLines >= lines.Count)
      throw _CutOff("in its comment");

    var at = 1 + header.CommentLines;
    List<FigletLetter> letters = [];
    while (letters.Count < FigletLetter.RequiredCount) {
      // Fonts from before the German letters end behind ~.
      if (letters.Count >= FigletLetter.AsciiCount && lines.Count - at < header.Height && _IsBlankFrom(lines, at))
        break;

      letters.Add(new() { Code = FigletLetter.RequiredCode(letters.Count), Lines = Take() });
    }

    for (; at < lines.Count; ) {
      var tag = lines[at++];
      if (!string.IsNullOrWhiteSpace(tag))
        letters.Add(new() { Code = _CodeOf(tag), Tag = tag, Lines = Take() });
    }

    return new() {
      Header = header,
      Comments = lines.GetRange(1, header.CommentLines),
      Letters = letters,
      Encoding = encoding,
      LineEnd = lineEnd,
      IsLastLineEnded = isLastEnded,
    };

    List<string> Take() {
      if (lines.Count - at < header.Height)
        throw _CutOff($"in letter {letters.Count + 1}");

      at += header.Height;
      return lines.GetRange(at - header.Height, header.Height);
    }
  }

  private static bool _IsBlankFrom(List<string> lines, int at) => lines.Skip(at).All(string.IsNullOrWhiteSpace);

  private static (List<string> Lines, string LineEnd, bool IsLastEnded) _Split(string text) {
    List<string> lines = [];
    var end = "";
    var start = 0;
    while (text.AsSpan(start).IndexOfAny('\r', '\n') is >= 0 and var length) {
      var at = start + length;
      var size = text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : 1;
      if (end.Length == 0)
        end = text.Substring(at, size);

      lines.Add(text[start..at]);
      start = at + size;
    }

    var isLastEnded = start == text.Length;
    if (!isLastEnded)
      lines.Add(text[start..]);

    return (lines, end.Length == 0 ? "\n" : end, isLastEnded);
  }

  /// <summary>The number at the start of a tag: decimal, octal behind 0, hexadecimal behind 0x.</summary>
  private static int _CodeOf(string tag) {
    var rest = tag.AsSpan().TrimStart();
    var isNegative = rest is ['-', ..];
    if (isNegative || rest is ['+', ..])
      rest = rest[1..];

    var numberBase = rest is ['0', 'x' or 'X', ..] ? 16 : rest is ['0', ..] ? 8 : 10;
    if (numberBase == 16)
      rest = rest[2..];

    var value = 0L;
    var digits = 0;
    foreach (var character in rest) {
      var digit = char.IsAsciiHexDigit(character) ? int.Parse([character], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : numberBase;
      if (digit >= numberBase || value > int.MaxValue)
        break;

      value = value * numberBase + digit;
      ++digits;
    }

    if (isNegative)
      value = -value;

    return digits > 0 && value is >= int.MinValue and <= int.MaxValue
      ? (int)value
      : throw new InvalidDataException($"{FigletFontFile.FormatName}: \"{(tag.Length > 40 ? tag[..40] : tag)}\" stands where the number of a letter should be.");
  }

  private static InvalidDataException _CutOff(string where) => new($"{FigletFontFile.FormatName}: the font is cut off {where}.");
}
