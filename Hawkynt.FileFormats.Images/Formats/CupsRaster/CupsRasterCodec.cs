using System;
using System.IO;

namespace FileFormat.CupsRaster;

/// <summary>The packing of version 2, which PWG raster and Apple's raster have too.</summary>
/// <remarks>
/// Converted from <c>raster-stream.c</c> of libcups (Apache-2.0). A line starts with how often it is repeated, less
/// one. Then come runs: a byte n below 128 and one unit to be repeated n + 1 times, a byte n above 128 and 257 - n
/// units to be taken as they are, or 128 alone for an empty rest of the line. A unit is a whole pixel where the
/// colours are chunked and one colour otherwise.
/// </remarks>
internal static class CupsRasterCodec {

  private const int _LONGEST_RUN = 128;
  private const int _LONGEST_REPEAT = 256;
  private const byte _EMPTY_REST = 128;

  /// <summary>Unpacks a page and says how many bytes it took; without a target it only checks them.</summary>
  /// <exception cref="InvalidDataException">The bytes end early, or a run or a repeat goes beyond its line or page.</exception>
  public static int Unpack(ReadOnlySpan<byte> data, CupsRasterHeader header, Span<byte> target) {
    var unit = header.BytesPerUnit;
    var length = header.BytesPerLine;
    var lines = header.Lines;
    var isWanted = !target.IsEmpty;
    var at = 0;
    for (var y = 0; y < lines;) {
      if (at >= data.Length)
        throw _Truncated(y, lines);

      var repeats = data[at++] + 1;
      if (repeats > lines - y)
        throw new InvalidDataException($"Line {y} is repeated {repeats} times, but only {lines - y} are left.");

      var line = isWanted ? target.Slice(checked(y * length), length) : default;
      for (var x = 0; x < length;) {
        if (at >= data.Length)
          throw _Truncated(y, lines);

        var code = data[at++];
        if (code == _EMPTY_REST) {
          if (isWanted)
            line[x..].Fill(header.IsAdditive ? (byte)0xFF : (byte)0);

          break;
        }

        var isLiteral = code > _EMPTY_REST;
        var count = (isLiteral ? 257 - code : code + 1) * unit;
        if (count > length - x)
          throw new InvalidDataException($"A run in line {y} goes {count - (length - x)} bytes beyond its end.");

        var stored = isLiteral ? count : unit;
        if (stored > data.Length - at)
          throw _Truncated(y, lines);

        if (isWanted) {
          var source = data.Slice(at, stored);
          if (isLiteral)
            source.CopyTo(line[x..]);
          else if (unit == 1)
            line.Slice(x, count).Fill(source[0]);
          else
            for (var i = 0; i < count; i += unit)
              source.CopyTo(line[(x + i)..]);
        }

        at += stored;
        x += count;
      }

      if (isWanted)
        for (var i = 1; i < repeats; ++i)
          line.CopyTo(target[checked((y + i) * length)..]);

      y += repeats;
    }

    return at;
  }

  private static InvalidDataException _Truncated(int line, int lines) => new($"The raster ends in line {line} of {lines}.");

  /// <summary>Packs a page, with the runs chosen as libcups chooses them.</summary>
  public static void Pack(ReadOnlySpan<byte> pixels, CupsRasterHeader header, Stream target) {
    var unit = header.BytesPerUnit;
    var length = header.BytesPerLine;
    var lines = header.Lines;
    for (var y = 0; y < lines;) {
      var line = pixels.Slice(checked(y * length), length);
      var repeats = 1;
      while (repeats < _LONGEST_REPEAT && y + repeats < lines && pixels.Slice(checked((y + repeats) * length), length).SequenceEqual(line))
        ++repeats;

      target.WriteByte((byte)(repeats - 1));
      _PackLine(line, unit, target);
      y += repeats;
    }
  }

  private static void _PackLine(ReadOnlySpan<byte> line, int unit, Stream target) {
    var units = line.Length / unit;
    for (var start = 0; start < units;) {
      var count = 1;
      if (_IsRepeated(line, unit, start)) {
        while (count < _LONGEST_RUN && start + count < units && _IsRepeated(line, unit, start + count - 1))
          ++count;

        target.WriteByte((byte)(count - 1));
        target.Write(line.Slice(start * unit, unit));
      } else {
        while (count < _LONGEST_RUN && start + count < units && !_IsRepeated(line, unit, start + count))
          ++count;

        // One unit alone is a run of one; 256 would not fit the byte.
        target.WriteByte(count == 1 ? (byte)0 : (byte)(257 - count));
        target.Write(line.Slice(start * unit, count * unit));
      }

      start += count;
    }
  }

  /// <summary>Whether the unit is followed by its like.</summary>
  private static bool _IsRepeated(ReadOnlySpan<byte> line, int unit, int index)
    => (index + 2) * unit <= line.Length && line.Slice(index * unit, unit).SequenceEqual(line.Slice((index + 1) * unit, unit));
}
