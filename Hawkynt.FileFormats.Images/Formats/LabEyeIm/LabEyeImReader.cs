using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.LabEyeIm;

/// <summary>Reads LabEye / IFUNC Image Memory files as Pillow's <c>ImImagePlugin</c> does.</summary>
public static class LabEyeImReader {

  /// <summary>What the header says, before any sample is looked at.</summary>
  internal sealed record Header(
    List<LabEyeImHeaderLine> Lines, string ImageType, LabEyeImLayout Layout, int Width, int Height, int FrameCount, bool HasLut, int DataOffset) {

    /// <summary>The mode once the lookup table has been looked at, as far as the bytes reach.</summary>
    public string ModeAfterLut(ReadOnlySpan<byte> data) {
      if (!this.HasLut || data.Length < this.DataOffset + LabEyeImFile.LutSize)
        return this.Layout.Mode;

      return new LabEyeImFile { ImageType = this.ImageType, Lut = data.Slice(this.DataOffset, LabEyeImFile.LutSize).ToArray() }.Mode;
    }
  }

  public static LabEyeImFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("IM file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static LabEyeImFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static LabEyeImFile FromSpan(ReadOnlySpan<byte> data) {
    if (!TryParseHeader(data, out var header, out var error))
      throw new InvalidDataException(error);

    var offset = header.DataOffset;
    byte[]? lut = null;
    if (header.HasLut) {
      if (data.Length - offset < LabEyeImFile.LutSize)
        throw new InvalidDataException("IM file ends inside its lookup table.");

      lut = data.Slice(offset, LabEyeImFile.LutSize).ToArray();
      offset += LabEyeImFile.LutSize;
    }

    var frameBytes = header.Layout.FrameBytes(header.Width, header.Height);
    var total = frameBytes * header.FrameCount;
    if (total > data.Length - offset)
      throw new InvalidDataException($"IM file holds {data.Length - offset} bytes of samples where {header.FrameCount} frame(s) of {header.Width}x{header.Height} \"{header.ImageType}\" need {total}.");

    return new() {
      HeaderLines = header.Lines,
      ImageType = header.ImageType,
      Width = header.Width,
      Height = header.Height,
      FrameCount = header.FrameCount,
      Lut = lut,
      Data = data.Slice(offset, (int)total).ToArray(),
      TrailingData = data[(offset + (int)total)..].ToArray(),
    };
  }

  /// <summary>Whether the bytes open with a header line whose key Pillow knows; enough for a 64-byte peek.</summary>
  internal static bool StartsWithKnownLine(ReadOnlySpan<byte> data) {
    var start = 0;
    while (start < data.Length && data[start] == (byte)'\r')
      ++start;

    var end = data[start..].IndexOf((byte)'\n');
    var line = end < 0 ? data[start..] : data.Slice(start, end);
    if (end < 0 && data.Length > LabEyeImFile.LongestLine)
      return false;

    if (line.Length + 1 > LabEyeImFile.LongestLine)
      return false;

    if (line.Length > 0 && line[^1] == (byte)'\r')
      line = line[..^1];

    // Cut off before the line ends, the key must still be whole.
    return _Split(line) is var (key, _) && LabEyeImFile.KnownKeys.Contains(key);
  }

  /// <summary>Parses the header; <paramref name="error"/> says why where it fails.</summary>
  internal static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out string error) {
    header = null!;
    if (data[..Math.Min(data.Length, LabEyeImFile.LongestLine)].IndexOf((byte)'\n') < 0) {
      error = "Not an IM file: no line end in its first 100 bytes.";
      return false;
    }

    var lines = new List<LabEyeImHeaderLine>();
    var known = 0;
    var position = 0;
    byte last;
    while (true) {
      if (position >= data.Length) {
        error = "IM file ends inside its header.";
        return false;
      }

      last = data[position];
      if (last == (byte)'\r') {
        ++position;
        continue;
      }

      if (last is 0 or 0x1A)
        break;

      var newline = data[position..].IndexOf((byte)'\n');
      var end = newline < 0 ? data.Length : position + newline + 1;
      var raw = data[position..end];
      if (raw.Length > LabEyeImFile.LongestLine) {
        error = "Not an IM file: a header line is longer than 100 bytes.";
        return false;
      }

      position = end;
      if (raw.EndsWith("\r\n"u8))
        raw = raw[..^2];
      else if (raw.EndsWith("\n"u8))
        raw = raw[..^1];

      if (_Split(raw) is not var (key, value)) {
        error = $"Syntax error in IM header: {Encoding.Latin1.GetString(raw)}";
        return false;
      }

      lines.Add(new(key, value));
      if (LabEyeImFile.KnownKeys.Contains(key))
        ++known;
    }

    if (known == 0) {
      error = "Not an IM file: none of the keys of its header is one IM defines.";
      return false;
    }

    // After a NUL the header runs to the next 0x1A.
    if (last == 0) {
      var marker = data[position..].IndexOf((byte)0x1A);
      if (marker < 0) {
        error = "IM file is cut off before the end of its header.";
        return false;
      }

      position += marker;
    }

    ++position;
    var imageType = lines.Where(static l => l.Key == LabEyeImFile.TypeKey).Select(static l => l.Value).LastOrDefault() ?? "Greyscale image";
    var layout = LabEyeImLayout.Of(imageType);
    if (layout == null) {
      error = LabEyeImLayout.IsListed(imageType)
        ? $"IM image type \"{imageType}\" is listed with a raw mode nothing can unpack; Pillow cannot read it either."
        : $"IM image type \"{imageType}\" is not one IM defines.";
      return false;
    }

    var (width, height) = (512, 512);
    if (lines.Where(static l => l.Key == LabEyeImFile.SizeKey).Select(static l => l.Value).LastOrDefault() is { } size) {
      var numbers = _Numbers(size);
      if (numbers is not [var w, var h] || w < 1 || h < 1) {
        error = $"IM image size \"{size}\" is not two whole numbers above zero.";
        return false;
      }

      (width, height) = (w, h);
    }

    var frames = 1;
    if (lines.Where(static l => l.Key == LabEyeImFile.FramesKey).Select(static l => l.Value).LastOrDefault() is { } count) {
      if (_Numbers(count) is not [var n] || n < 1) {
        error = $"IM frame count \"{count}\" is not a whole number above zero.";
        return false;
      }

      frames = n;
    }

    if (layout.FrameBytes(width, height) * frames > int.MaxValue) {
      error = $"IM file states {frames} frame(s) of {width}x{height}, more than can be held.";
      return false;
    }

    header = new(lines, imageType, layout, width, height, frames, lines.Any(static l => l.Key == LabEyeImFile.LutKey), position);
    error = "";
    return true;
  }

  /// <summary>Pillow's <c>^([A-Za-z][^:]*):[ \t]*(.*)[ \t]*$</c>.</summary>
  private static (string Key, string Value)? _Split(ReadOnlySpan<byte> line) {
    if (line.IsEmpty || !char.IsAsciiLetter((char)line[0]))
      return null;

    var colon = line.IndexOf((byte)':');
    if (colon < 0 || line.IndexOf((byte)'\n') >= 0)
      return null;

    var value = line[(colon + 1)..];
    var skip = 0;
    while (skip < value.Length && value[skip] is (byte)' ' or (byte)'\t')
      ++skip;

    return (Encoding.Latin1.GetString(line[..colon]), Encoding.Latin1.GetString(value[skip..]));
  }

  /// <summary>Numbers separated by <c>*</c> or <c>,</c>; null where one is not a whole number.</summary>
  private static int[]? _Numbers(string text) {
    var parts = text.Replace('*', ',').Split(',');
    var numbers = new int[parts.Length];
    for (var i = 0; i < parts.Length; ++i)
      if (!int.TryParse(parts[i], NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numbers[i]))
        return null;

    return numbers;
  }
}
