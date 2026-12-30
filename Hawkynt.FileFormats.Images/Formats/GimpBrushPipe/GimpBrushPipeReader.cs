using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.GimpBrushPipe;

/// <summary>Reads GIMP brush pipes (.gih) from bytes, streams, or file paths.</summary>
public static class GimpBrushPipeReader {

  /// <summary>A line of the header has fewer bytes than this.</summary>
  internal const int LineLimit = 1024;

  /// <summary>The most bytes the name of a brush takes, its closing zero included.</summary>
  internal const int BrushNameLimit = 256;

  /// <summary>The size of a brush's header without its name; version 1 lacks the last two fields.</summary>
  internal const int BrushHeaderSize = 28;
  internal const int VersionOneHeaderSize = 20;
  internal const int PatternHeaderSize = 24;

  /// <summary>What CinePaint writes for the depth of its 16-bit masks.</summary>
  internal const int CinePaintDepth = 18;

  private readonly record struct _Lines(string Name, int Count, string Parameters, int Length);

  private readonly record struct _BrushHeader(int Version, int Width, int Height, GimpBrushPipeCellKind Kind, int Spacing, int FixedSize, int Size) {
    public long PixelBytes => (long)this.Width * this.Height * GimpBrushPipeCell.BytesPerPixelOf(this.Kind);
  }

  public static GimpBrushPipeFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GIMP brush pipe not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static GimpBrushPipeFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static GimpBrushPipeFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GimpBrushPipeFile FromSpan(ReadOnlySpan<byte> data) {
    if (_ReadLines(data, out var error) is not { } lines)
      throw new InvalidDataException(error);

    // The number of brushes is only believed as far as there are brushes.
    var cells = new List<GimpBrushPipeCell>();
    var rest = data[lines.Length..];
    while (cells.Count < lines.Count)
      try {
        cells.Add(_ReadCell(ref rest));
      } catch (InvalidDataException exception) {
        throw new InvalidDataException($"GIMP brush pipe, brush {cells.Count + 1} of {lines.Count}: {exception.Message}", exception);
      }

    return new() { Name = lines.Name, ParameterText = lines.Parameters, Cells = cells };
  }

  /// <summary>Whether the bytes open with the two lines and the header of a brush.</summary>
  internal static bool IsPipe(ReadOnlySpan<byte> data)
    => _ReadLines(data, out _) is { } lines && _ReadHeader(data[lines.Length..], out _) != null;

  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    if (_ReadLines(data, out _) is not { } lines)
      return null;

    var rest = data[lines.Length..];
    if (_ReadHeader(rest, out _) is not { } header)
      return null;

    var kind = header.Kind;
    if (kind == GimpBrushPipeCellKind.Mask) {
      var end = header.Size + header.PixelBytes;
      if (rest.Length >= end + PatternHeaderSize) {
        if (_PatternHeaderSize(rest[(int)end..], header) > 0)
          kind = GimpBrushPipeCellKind.MaskAndPattern;
      } else if (lines.Parameters.Length == 0 && (rest.Length != end || lines.Count > 1))
        // Files without parameters are those that may have patterns, and it does not show yet.
        return null;
    }

    return kind is GimpBrushPipeCellKind.Mask or GimpBrushPipeCellKind.FloatMask
      ? new(header.Width, header.Height, 8, "Grayscale", "None", lines.Count)
      : new(header.Width, header.Height, 32, "RGBA", "None", lines.Count);
  }

  private static _Lines? _ReadLines(ReadOnlySpan<byte> data, out string error) {
    error = "Not a GIMP brush pipe: it does not start with a line for the name.";
    var name = _Line(data);
    if (name <= 0)
      return null;

    error = "Not a GIMP brush pipe: its second line does not start with the number of brushes.";
    var second = data[(name + 1)..];
    var length = _Line(second);
    if (length <= 0)
      return null;

    var text = second[..length].TrimStart(" \t\r\v\f"u8);
    var digits = 0;
    var count = 0L;
    for (; digits < text.Length && text[digits] is >= (byte)'0' and <= (byte)'9'; ++digits)
      count = Math.Min(count * 10 + text[digits] - '0', int.MaxValue);

    if (count < 1)
      return null;

    return new(_Text(data[..name]), (int)count, _Text(text[digits..].TrimStart(" \t\r\v\f"u8)), name + 1 + length + 1);
  }

  /// <summary>How long the line is, or -1 if none ends within the limit.</summary>
  private static int _Line(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, LineLimit)].IndexOf((byte)'\n');

  private static _BrushHeader? _ReadHeader(ReadOnlySpan<byte> data, out string error) {
    error = "the file ends within its header.";
    if (data.Length < VersionOneHeaderSize)
      return null;

    var size = BinaryPrimitives.ReadUInt32BigEndian(data);
    var version = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    var height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    var depth = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);

    error = $"version {version} is unknown, there are 1, 2 and 3.";
    if (version is < 1 or > 3)
      return null;

    error = $"{width}x{height} pixels; each side has 1 to {GimpBrushPipeCell.MaximumSize}.";
    if (width is < 1 or > GimpBrushPipeCell.MaximumSize || height is < 1 or > GimpBrushPipeCell.MaximumSize)
      return null;

    error = $"depth {depth} is unknown in version {version}; GIMP has masks (1), colours with a mask (4) and CinePaint's masks (2, or 18 in version 3).";
    GimpBrushPipeCellKind kind;
    switch (version, depth) {
      case (< 3, 1): kind = GimpBrushPipeCellKind.Mask; break;
      case (< 3, 4): kind = GimpBrushPipeCellKind.Color; break;
      case (< 3, 2) or (3, CinePaintDepth): kind = GimpBrushPipeCellKind.FloatMask; break;
      default: return null;
    }

    var fixedSize = version == 1 ? VersionOneHeaderSize : BrushHeaderSize;
    error = $"a header of {size} bytes; it has {fixedSize} and up to {BrushNameLimit} for the name.";
    if (size < fixedSize || size > fixedSize + BrushNameLimit)
      return null;

    var spacing = (uint)GimpBrushPipeCell.VersionOneSpacing;
    if (version > 1) {
      error = "the file ends within its header.";
      if (data.Length < BrushHeaderSize)
        return null;

      error = "the letters GIMP are missing in its header.";
      if (!data.Slice(20, 4).SequenceEqual("GIMP"u8))
        return null;

      spacing = BinaryPrimitives.ReadUInt32BigEndian(data[24..]);
    }

    return new((int)version, (int)width, (int)height, kind, (int)spacing, fixedSize, (int)size);
  }

  private static GimpBrushPipeCell _ReadCell(ref ReadOnlySpan<byte> data) {
    if (_ReadHeader(data, out var error) is not { } header)
      throw new InvalidDataException(error);

    if (data.Length - header.Size < header.PixelBytes)
      throw new InvalidDataException($"{header.Width}x{header.Height} pixels take {header.PixelBytes} bytes behind a header of {header.Size}, {data.Length} are left.");

    var result = new GimpBrushPipeCell {
      Width = header.Width,
      Height = header.Height,
      Kind = header.Kind,
      Version = header.Version,
      Spacing = header.Spacing,
      Name = _Name(data[header.FixedSize..header.Size]),
      PixelData = data.Slice(header.Size, (int)header.PixelBytes).ToArray(),
    };
    data = data[(header.Size + (int)header.PixelBytes)..];

    if (header.Kind != GimpBrushPipeCellKind.Mask || _PatternHeaderSize(data, header) is not (> 0 and var patternHeader))
      return result;

    var colors = header.PixelBytes * 3;
    if (data.Length - patternHeader < colors)
      throw new InvalidDataException($"the colours of {header.Width}x{header.Height} pixels take {colors} bytes behind a header of {patternHeader}, {data.Length} are left.");

    result = result with {
      Kind = GimpBrushPipeCellKind.MaskAndPattern,
      PatternName = _Name(data[PatternHeaderSize..(int)patternHeader]),
      PatternData = data.Slice((int)patternHeader, (int)colors).ToArray(),
    };
    data = data[(int)(patternHeader + colors)..];
    return result;
  }

  /// <summary>The size of the header of a pattern that has the colours of this mask, or 0 if something else follows.</summary>
  private static long _PatternHeaderSize(ReadOnlySpan<byte> data, _BrushHeader brush) {
    if (data.Length < PatternHeaderSize || !data.Slice(20, 4).SequenceEqual("GPAT"u8))
      return 0;

    var size = BinaryPrimitives.ReadUInt32BigEndian(data);
    return size > PatternHeaderSize
      && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == 1
      && BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == brush.Width
      && BinaryPrimitives.ReadUInt32BigEndian(data[12..]) == brush.Height
      && BinaryPrimitives.ReadUInt32BigEndian(data[16..]) == 3
        ? size
        : 0;
  }

  /// <summary>The text up to the closing zero, or null where there is no room for one.</summary>
  private static string? _Name(ReadOnlySpan<byte> data) {
    if (data.IsEmpty)
      return null;

    var end = data.IndexOf((byte)0);
    return _Text(end < 0 ? data : data[..end]);
  }

  /// <summary>UTF-8, or Latin-1 where it is not that: GIMP wrote what the system used before version 2.</summary>
  private static string _Text(ReadOnlySpan<byte> data)
    => (System.Text.Unicode.Utf8.IsValid(data) ? Encoding.UTF8 : Encoding.Latin1).GetString(data);
}
