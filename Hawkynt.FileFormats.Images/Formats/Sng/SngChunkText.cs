using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Writes the chunks that have a block of their own.</summary>
/// <remarks>
/// <c>sng</c> refuses a whole file for a block it does not like: an empty text, an offset of zero, a minus sign. Such a chunk has no
/// block here, so that it is written as a private one, which the program takes as it is.
/// </remarks>
internal static class SngChunkText {

  private static readonly string[] _Equations = ["linear", "euler", "exponential", "hyperbolic"];

  /// <summary>The longest text the program takes, and the longest it takes with the escapes in it.</summary>
  private const int _MaximumText = 8187, _MaximumQuoted = 16383;

  /// <summary>Writes a chunk, unless it has no block of its own or its content does not fit into that.</summary>
  public static bool TryWrite(SngText text, PngChunk chunk, PngFile picture) {
    List<string>? lines;
    try {
      lines = _LinesOf(chunk.Type, chunk.Data, picture.ColorType, picture);
    } catch (InvalidDataException) {
      // Its compressed part is damaged.
      lines = null;
    }

    if (lines == null)
      return false;

    if (lines.Count == 1)
      text.Line($"{chunk.Type} {{{lines[0]}}}");
    else {
      text.Line(chunk.Type + " {");
      foreach (var line in lines)
        text.Line("    " + line);
      text.Line("}");
    }

    return true;
  }

  private static List<string>? _LinesOf(string type, ReadOnlySpan<byte> data, PngColorType color, PngFile picture) => type switch {
    "gAMA" when data.Length == 4 => [_Fixed(data)],
    "sRGB" when data.Length == 1 => [$"{data[0]}"],
    "cHRM" when data.Length == 32 => [
      $"white: ({_Fixed(data)}, {_Fixed(data[4..])});",
      $"red:   ({_Fixed(data[8..])}, {_Fixed(data[12..])});",
      $"green: ({_Fixed(data[16..])}, {_Fixed(data[20..])});",
      $"blue:  ({_Fixed(data[24..])}, {_Fixed(data[28..])});",
    ],
    "sBIT" => _Samples(data, _ChannelsOf(color), 1, color == PngColorType.Palette ? 8 : picture.BitDepth),
    "bKGD" => color == PngColorType.Palette ? data.Length == 1 ? [$"index: {data[0]};"] : null : _Samples(data, _ChannelsOf(color & ~PngColorType.GrayscaleAlpha), 2, ushort.MaxValue),
    "tRNS" when color == PngColorType.Palette => data.IsEmpty ? null : _Numbers(data, 1),
    "tRNS" when color is PngColorType.Grayscale or PngColorType.RGB => _Samples(data, _ChannelsOf(color), 2, ushort.MaxValue),
    "hIST" when color == PngColorType.Palette && data.Length == picture.PaletteCount * 2 => _Numbers(data, 2),
    "pHYs" when data.Length == 9 && data[8] <= 1 && _IsPositive(data) && _IsPositive(data[4..])
      => [$"xpixels: {_Long(data)}; ypixels: {_Long(data[4..])};{(data[8] == 1 ? " per: meter;" : "")}"],
    "oFFs" when data.Length == 9 && data[8] <= 1 && _IsPositive(data) && _IsPositive(data[4..]) => [$"xoffset: {_Long(data)}; yoffset: {_Long(data[4..])}; unit: {(data[8] == 1 ? "micrometers" : "pixels")};"],
    "tIME" when data.Length == 7 && data[2] is >= 1 and <= 12 && data[3] is >= 1 and <= 31 && data[4] < 24 && data[5] < 60 && data[6] <= 60 => [
      $"year: {_Short(data)}; month: {data[2]}; day: {data[3]};",
      $"hour: {data[4]}; minute: {data[5]}; second: {data[6]};",
    ],
    "gIFg" when data.Length == 4 => [$"disposal: {data[0]}; input: {data[1]}; delay: {(_Short(data[2..]) / 100.0).ToString("0.00", CultureInfo.InvariantCulture)};"],
    "gIFx" => _GifApplication(data),
    "sCAL" => _Scale(data),
    "pCAL" => _Calibration(data),
    "sPLT" => _SuggestedPalette(data),
    "tEXt" => _Text(data),
    "zTXt" => _CompressedText(data),
    "iTXt" => _InternationalText(data),
    "iCCP" => _Profile(data),
    _ => null,
  };

  private static string[] _ChannelsOf(PngColorType color) => color switch {
    PngColorType.RGB or PngColorType.Palette => ["red", "green", "blue"],
    PngColorType.RGBA => ["red", "green", "blue", "alpha"],
    PngColorType.GrayscaleAlpha => ["gray", "alpha"],
    _ => ["gray"],
  };

  private static int _Short(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data);

  private static int _Long(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data);

  private static bool _IsPositive(ReadOnlySpan<byte> data) => _Long(data) is > 0 and < int.MaxValue;

  /// <summary>Whether this is a keyword of PNG: 1 to 79 visible characters of Latin-1, with single spaces between them.</summary>
  private static bool _IsKeyword(ReadOnlySpan<byte> text)
    => text.Length is > 0 and < 80 && text[0] != ' ' && text[^1] != ' ' && text.IndexOf("  "u8) < 0
       && !text.ContainsAnyInRange((byte)0, (byte)31) && !text.ContainsAnyInRange((byte)127, (byte)160);

  private static bool _IsText(ReadOnlySpan<byte> text)
    => text.Length is > 0 and <= _MaximumText && !text.Contains((byte)0) && SngText.Quoted(text).Length - 2 <= _MaximumQuoted;

  private static string _Fixed(ReadOnlySpan<byte> data)
    => (BinaryPrimitives.ReadUInt32BigEndian(data) / SngChunkBuilder.One).ToString("0.0####", CultureInfo.InvariantCulture);

  private static List<string>? _Samples(ReadOnlySpan<byte> data, string[] names, int size, int maximum) {
    if (data.Length != names.Length * size)
      return null;

    var line = new StringBuilder();
    for (var i = 0; i < names.Length; ++i) {
      var value = size == 1 ? data[i] : _Short(data[(i * 2)..]);
      if (value > maximum)
        return null;

      line.Append(i > 0 ? " " : "").Append(names[i]).Append(": ").Append(value).Append(';');
    }

    return [line.ToString()];
  }

  private static List<string> _Numbers(ReadOnlySpan<byte> data, int size) {
    const int perLine = 16;
    var result = new List<string>();
    for (var i = 0; i < data.Length / size; ++i) {
      var number = (size == 1 ? data[i] : _Short(data[(i * 2)..])).ToString(CultureInfo.InvariantCulture);
      if (i % perLine == 0)
        result.Add(number);
      else
        result[^1] += " " + number;
    }

    return result;
  }

  /// <summary>Cuts off the part before the next zero, or the rest where there is none.</summary>
  private static ReadOnlySpan<byte> _NextPart(ref ReadOnlySpan<byte> data, out bool isLast) {
    var length = data.IndexOf((byte)0);
    isLast = length < 0;
    var result = isLast ? data : data[..length];
    data = isLast ? default : data[(length + 1)..];
    return result;
  }

  private static List<string>? _Scale(ReadOnlySpan<byte> data) {
    if (data.IsEmpty || data[0] is not (1 or 2))
      return null;

    var unit = data[0] == 1 ? "meter" : "radian";
    data = data[1..];
    var width = _NextPart(ref data, out var isLast);
    return !isLast && _IsPlainNumber(width) && _IsPlainNumber(data)
      ? [$"unit: {unit}; width: {_WithLeadingDigit(width)}; height: {_WithLeadingDigit(data)};"]
      : null;
  }

  /// <summary>Gives a number the zero before its point that <c>sng</c> needs; libpng stores <c>.5</c>.</summary>
  private static string _WithLeadingDigit(ReadOnlySpan<byte> text) => (text[0] == '.' ? "0" : "") + Encoding.ASCII.GetString(text);

  private static bool _IsPlainNumber(ReadOnlySpan<byte> text) => text.ContainsAnyInRange((byte)'1', (byte)'9') && !text.ContainsAnyExcept("0123456789."u8) && text.Count((byte)'.') < 2;

  private static List<string>? _GifApplication(ReadOnlySpan<byte> data) {
    const int identifier = 8, code = 3;
    return data.Length < identifier + code || data.Length > _MaximumText || data[..(identifier + code)].Contains((byte)0)
      ? null
      : [$"identifier: {SngText.Quoted(data[..identifier])}; code: {SngText.Quoted(data[identifier..(identifier + code)])};", .. _Data("data: ", data[(identifier + code)..])];
  }

  private static string[] _Data(string leader, ReadOnlySpan<byte> data) {
    var text = new SngText();
    text.Data(leader, data);
    return Encoding.Latin1.GetString(text.ToArray()).TrimEnd('\n').Split('\n');
  }

  private static List<string>? _Calibration(ReadOnlySpan<byte> data) {
    var name = _NextPart(ref data, out var isLast);
    if (isLast || !_IsKeyword(name) || data.Length < 10 || data[8] >= _Equations.Length || _Long(data) is < 0 or int.MaxValue || _Long(data[4..]) is < 0 or int.MaxValue)
      return null;

    var (count, equation) = (data[9], _Equations[data[8]]);
    if (count != data[8] switch { 0 => 2, 3 => 4, _ => 3 })
      return null;

    var result = new List<string> { $"name: {SngText.Quoted(name)};", $"x0: {_Long(data)}; x1: {_Long(data[4..])};", $"mapping: {equation};" };
    data = data[10..];
    var unit = _NextPart(ref data, out isLast);
    if (!_IsKeyword(unit))
      return null;

    result.Add($"unit: {SngText.Quoted(unit)};");

    var line = new StringBuilder("parameters:");
    for (var i = 0; i < count; ++i)
      if (isLast)
        return null;
      else
        line.Append(' ').Append(SngText.Quoted(_NextPart(ref data, out isLast)));

    result.Add(line.Append(';').ToString());
    return isLast ? result : null;
  }

  private static List<string>? _SuggestedPalette(ReadOnlySpan<byte> data) {
    var name = _NextPart(ref data, out var isLast);
    if (isLast || !_IsKeyword(name) || data.Length < 2 || data[0] is not (8 or 16))
      return null;

    var isWide = data[0] == 16;
    var (sample, size) = isWide ? (2, 10) : (1, 6);
    data = data[1..];
    if (data.Length % size != 0 || data.Length / size > 256)
      return null;

    var result = new List<string> { $"name: {SngText.Quoted(name)};", $"depth: {sample * 8};" };
    for (; !data.IsEmpty; data = data[size..]) {
      var (red, green, blue, alpha) = isWide
        ? (_Short(data), _Short(data[2..]), _Short(data[4..]), _Short(data[6..]))
        : (data[0], data[1], data[2], data[3]);
      result.Add($"({red,3},{green,3},{blue,3}), {alpha,3}, {_Short(data[(size - 2)..]),3};");
    }

    return result;
  }

  private static List<string>? _Text(ReadOnlySpan<byte> data) {
    var keyword = _NextPart(ref data, out var isLast);
    return isLast || !_IsKeyword(keyword) || !_IsText(data) ? null : [$"keyword: {SngText.Quoted(keyword)};", $"text: {SngText.Quoted(data)};"];
  }

  private static List<string>? _CompressedText(ReadOnlySpan<byte> data) {
    var keyword = _NextPart(ref data, out var isLast);
    return isLast || !_IsKeyword(keyword) || data.IsEmpty || data[0] != 0 || _TryInflate(data[1..]) is not { } text || !_IsText(text)
      ? null
      : [$"keyword: {SngText.Quoted(keyword)};", $"text: {SngText.Quoted(text)};"];
  }

  private static List<string>? _InternationalText(ReadOnlySpan<byte> data) {
    var keyword = _NextPart(ref data, out var isLast);
    if (isLast || !_IsKeyword(keyword) || data.Length < 2 || data[0] > 1 || data[1] != 0)
      return null;

    var isCompressed = data[0] == 1;
    data = data[2..];
    var language = _NextPart(ref data, out isLast);
    if (isLast || !_IsKeyword(language))
      return null;

    var translated = _NextPart(ref data, out isLast);
    if (isLast || !_IsText(translated))
      return null;

    var text = isCompressed ? _TryInflate(data) : data.ToArray();
    if (text == null || !_IsText(text))
      return null;

    var result = new List<string> {
      $"language: {SngText.Quoted(language)};",
      $"keyword: {SngText.Quoted(keyword)};",
      $"translated: {SngText.Quoted(translated)};",
      $"text: {SngText.Quoted(text)};",
    };
    if (isCompressed)
      result.Add("compressed;");
    return result;
  }

  private static List<string>? _Profile(ReadOnlySpan<byte> data) {
    var name = _NextPart(ref data, out var isLast);
    if (isLast || !_IsKeyword(name) || data.IsEmpty || data[0] != 0 || _TryInflate(data[1..]) is not { Length: > 0 } profile)
      return null;

    return [$"name: {SngText.Quoted(name)};", .. _Data("profile: ", profile)];
  }

  /// <summary>Unpacks a part of a chunk, unless it is far larger than a text or a profile ever is.</summary>
  private static byte[]? _TryInflate(ReadOnlySpan<byte> data) {
    const int maximum = 1 << 26;
    using var input = new MemoryStream(data.ToArray());
    using var inflate = new ZLibStream(input, CompressionMode.Decompress);
    using var output = new MemoryStream();
    var buffer = new byte[81920];
    for (int read; (read = inflate.Read(buffer)) > 0;) {
      output.Write(buffer, 0, read);
      if (output.Length > maximum)
        return null;
    }

    return output.ToArray();
  }
}
