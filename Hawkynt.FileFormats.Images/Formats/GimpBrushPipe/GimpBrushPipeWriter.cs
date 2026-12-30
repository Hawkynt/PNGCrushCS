using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.GimpBrushPipe;

/// <summary>Assembles the bytes of GIMP brush pipes.</summary>
public static class GimpBrushPipeWriter {

  private const int _PATTERN_NAME_LIMIT = 256;

  public static byte[] ToBytes(GimpBrushPipeFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Cells.Count == 0)
      throw new ArgumentException("A GIMP brush pipe has at least one brush.", nameof(file));

    using var result = new MemoryStream();
    result.Write(_Line(file.Name, "Untitled"));
    var count = file.Cells.Count.ToString(CultureInfo.InvariantCulture);
    result.Write(_Line(file.ParameterText.Length == 0 ? count : count + " " + file.ParameterText, count));
    foreach (var cell in file.Cells)
      _Write(result, cell);

    return result.ToArray();
  }

  /// <summary>A line GIMP can read: on one line, not empty, and not longer than it takes.</summary>
  private static byte[] _Line(string text, string fallback) {
    text = text.Replace('\n', ' ');
    return [.. _Cut(text.Length == 0 ? fallback : text, GimpBrushPipeReader.LineLimit - 1), (byte)'\n'];
  }

  private static void _Write(Stream result, GimpBrushPipeCell cell) {
    if (cell.Width is < 1 or > GimpBrushPipeCell.MaximumSize || cell.Height is < 1 or > GimpBrushPipeCell.MaximumSize)
      throw new ArgumentException($"A brush of {cell.Width}x{cell.Height} pixels; GIMP takes 1 to {GimpBrushPipeCell.MaximumSize} each way.", nameof(cell));

    var pixels = (long)cell.Width * cell.Height;
    if (cell.PixelData.Length != pixels * cell.BytesPerPixel)
      throw new ArgumentException($"A brush of {cell.Width}x{cell.Height} pixels takes {pixels * cell.BytesPerPixel} bytes, not {cell.PixelData.Length}.", nameof(cell));

    if (cell.Version is < 1 or > 3 || cell.Version == 3 && cell.Kind != GimpBrushPipeCellKind.FloatMask)
      throw new ArgumentException($"Version {cell.Version} has no brush of kind {cell.Kind}.", nameof(cell));

    var depth = cell.Version == 3 ? GimpBrushPipeReader.CinePaintDepth : cell.BytesPerPixel;
    var name = _Name(cell.Name, GimpBrushPipeReader.BrushNameLimit);
    var header = new byte[cell.Version == 1 ? GimpBrushPipeReader.VersionOneHeaderSize : GimpBrushPipeReader.BrushHeaderSize];
    _WriteNumbers(header, header.Length + name.Length, cell.Version, cell.Width, cell.Height, depth);
    if (cell.Version != 1) {
      "GIMP"u8.CopyTo(header.AsSpan(20));
      BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), cell.Spacing);
    }

    result.Write(header);
    result.Write(name);
    result.Write(cell.PixelData);
    if (cell.Kind != GimpBrushPipeCellKind.MaskAndPattern)
      return;

    if (cell.PatternData?.Length != pixels * 3)
      throw new ArgumentException($"The colours of {cell.Width}x{cell.Height} pixels take {pixels * 3} bytes, not {cell.PatternData?.Length ?? 0}.", nameof(cell));

    // A pattern without room for a name is not taken for the colours of the brush.
    var patternName = _Name(cell.PatternName ?? string.Empty, _PATTERN_NAME_LIMIT);
    var pattern = new byte[GimpBrushPipeReader.PatternHeaderSize];
    _WriteNumbers(pattern, pattern.Length + patternName.Length, 1, cell.Width, cell.Height, 3);
    "GPAT"u8.CopyTo(pattern.AsSpan(20));
    result.Write(pattern);
    result.Write(patternName);
    result.Write(cell.PatternData);
  }

  private static void _WriteNumbers(Span<byte> target, params ReadOnlySpan<int> numbers) {
    for (var i = 0; i < numbers.Length; ++i)
      BinaryPrimitives.WriteInt32BigEndian(target[(i * 4)..], numbers[i]);
  }

  private static byte[] _Name(string? name, int limit) => name == null ? [] : [.. _Cut(name.Replace("\0", string.Empty), limit - 1), 0];

  /// <summary>The UTF-8 of as many whole characters as fit.</summary>
  private static byte[] _Cut(string text, int limit) {
    var bytes = Encoding.UTF8.GetBytes(text);
    if (bytes.Length <= limit)
      return bytes;

    while (limit > 0 && (bytes[limit] & 0xC0) == 0x80)
      --limit;

    return bytes[..limit];
  }
}
