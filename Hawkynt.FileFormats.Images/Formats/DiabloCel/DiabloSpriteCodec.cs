using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.DiabloCel;

/// <summary>How a frame of a Diablo level tile CEL is stored, as the level's MIN file would name it.</summary>
public enum DiabloLevelFrameType {
  /// <summary>Type 0: 32x32 opaque indices.</summary>
  Square = 0,
  /// <summary>Type 1: the ordinary CEL encoding, 32 wide.</summary>
  Transparent = 1,
  /// <summary>Type 2: a floor triangle, transparent on the left.</summary>
  LeftTriangle = 2,
  /// <summary>Type 3: a floor triangle, transparent on the right.</summary>
  RightTriangle = 3,
  /// <summary>Type 4: a wall bottom, the lower half transparent on the left.</summary>
  LeftTrapezoid = 4,
  /// <summary>Type 5: a wall bottom, the lower half transparent on the right.</summary>
  RightTrapezoid = 5,
}

/// <summary>One frame: palette indices and which of them are drawn, rows from the top.</summary>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows.</param>
/// <param name="Pixels">Palette indices; meaningful where <see cref="Opaque"/> is set.</param>
/// <param name="Opaque">Which pixels are drawn.</param>
/// <param name="LevelType">For a frame of a level tile CEL, how it was stored; null otherwise.</param>
public sealed record DiabloFrame(int Width, int Height, byte[] Pixels, bool[] Opaque, DiabloLevelFrameType? LevelType = null);

/// <summary>The frame tables, frame headers and pixel encodings shared by CEL and CL2.</summary>
internal static class DiabloSpriteCodec {

  /// <summary>Size of the optional frame header: five 16-bit offsets to the 32-line blocks.</summary>
  public const int FrameHeaderSize = 10;

  /// <summary>Lines a frame-header block covers.</summary>
  public const int BlockLines = 32;

  /// <summary>Pixels the frames of one file may add up to.</summary>
  public const long MaxPixels = 1L << 26;

  /// <summary>Widest frame tried when the width has to be inferred.</summary>
  private const int _MAX_INFERRED_WIDTH = 4096;

  private const int _TILE = 32;
  private const int _SQUARE_SIZE = 0x400;
  private const int _TRIANGLE_SIZE = 0x220;
  private const int _TRAPEZOID_SIZE = 0x320;

  /// <summary>A frame's bytes within the file.</summary>
  public readonly record struct FrameSpan(int Start, int End);

  /// <summary>
  /// The groups of a file: either one frame table (count, offsets, end = file size) or a list of
  /// group offsets each leading to such a table, the next group (or the file end) closing it.
  /// </summary>
  public static List<List<FrameSpan>>? ParseTables(ReadOnlySpan<byte> data, out bool grouped, out string? error) {
    grouped = false;
    error = null;
    if (data.Length < 12) {
      error = "Data too small for a frame table.";
      return null;
    }

    var first = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (first >= 1 && first <= (data.Length - 8) / 4 && BinaryPrimitives.ReadUInt32LittleEndian(data[(4 + 4 * (int)first)..]) == data.Length) {
      var table = _ParseTable(data, 0, data.Length, strict: true, out error);
      return table == null ? null : [table];
    }

    // Grouped: the first offset is the size of the group offset list.
    if (first < 8 || first % 4 != 0 || first >= data.Length) {
      error = "Neither a frame table nor a list of groups.";
      return null;
    }

    grouped = true;
    var count = (int)first / 4;
    var groups = new List<List<FrameSpan>>(count);
    var previousStart = 0u;
    for (var g = 0; g < count; ++g) {
      // A group's table often sits with the others and its frames after all of them, so a group
      // reaches to the end of the file; its offsets count from the group's start.
      var start = BinaryPrimitives.ReadUInt32LittleEndian(data[(4 * g)..]);
      if (start < first || start <= previousStart || start >= data.Length) {
        error = $"Group {g} lies outside the file.";
        return null;
      }

      previousStart = start;
      var table = _ParseTable(data, (int)start, data.Length, strict: false, out error);
      if (table == null)
        return null;

      groups.Add(table);
    }

    return groups;
  }

  /// <summary>
  /// A frame table at <paramref name="start"/>. Strict: the frames follow the table directly and the
  /// last ends at <paramref name="end"/>; otherwise they only have to lie in order before it.
  /// </summary>
  private static List<FrameSpan>? _ParseTable(ReadOnlySpan<byte> data, int start, int end, bool strict, out string? error) {
    error = null;
    var size = end - start;
    if (size < 12) {
      error = "Frame table too small.";
      return null;
    }

    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[start..]);
    if (count < 1 || count > (size - 8) / 4) {
      error = $"Frame count {count} does not fit its table.";
      return null;
    }

    var frames = new List<FrameSpan>((int)count);
    var previous = BinaryPrimitives.ReadUInt32LittleEndian(data[(start + 4)..]);
    if (strict ? previous != 8 + 4 * count : previous < 8 + 4 * count) {
      error = "The first frame does not follow the frame table.";
      return null;
    }

    for (var i = 1; i <= count; ++i) {
      var next = BinaryPrimitives.ReadUInt32LittleEndian(data[(start + 4 + 4 * i)..]);
      if (next <= previous || next > size) {
        error = $"Frame {i - 1} offsets are out of order or outside the data.";
        return null;
      }

      frames.Add(new(start + (int)previous, start + (int)next));
      previous = next;
    }

    if (strict && previous != size) {
      error = "The frame table does not end at the end of its data.";
      return null;
    }

    return frames;
  }

  /// <summary>Whether the frame starts with the five-word header (first word 10).</summary>
  public static bool HasFrameHeader(ReadOnlySpan<byte> frame)
    => frame.Length > FrameHeaderSize && BinaryPrimitives.ReadUInt16LittleEndian(frame) == FrameHeaderSize;

  /// <summary>
  /// The width the frame header gives: the pixels of the first 32-line block over 32, when the
  /// frame has a second block. Zero when it does not say.
  /// </summary>
  public static int WidthFromHeader(ReadOnlySpan<byte> frame, bool cl2) {
    if (!HasFrameHeader(frame))
      return 0;

    int second = BinaryPrimitives.ReadUInt16LittleEndian(frame[2..]);
    if (second <= FrameHeaderSize || second > frame.Length)
      return 0;

    var pixels = cl2 ? _Cl2PixelCount(frame[FrameHeaderSize..second]) : _CelPixelCount(frame[FrameHeaderSize..second]);
    return pixels > 0 && pixels % BlockLines == 0 ? (int)(pixels / BlockLines) : 0;
  }

  /// <summary>
  /// The widths the CEL runs allow, smallest first: the pixel count divides by the width and no
  /// run crosses a line end. Empty when the data is not CEL runs.
  /// </summary>
  public static List<int> CelWidths(ReadOnlySpan<byte> body) {
    var widths = new List<int>();
    var total = _CelPixelCount(body);
    if (total <= 0)
      return widths;

    for (var w = 1; w <= Math.Min(total, _MAX_INFERRED_WIDTH); ++w)
      if (total % w == 0 && _CelFits(body, w))
        widths.Add(w);

    return widths;
  }

  /// <summary>The widths the CL2 commands allow: opaque runs stay on their line; transparent ones may wrap.</summary>
  public static List<int> Cl2Widths(ReadOnlySpan<byte> body) {
    var widths = new List<int>();
    var total = _Cl2PixelCount(body);
    if (total <= 0)
      return widths;

    for (var w = 1; w <= Math.Min(total, _MAX_INFERRED_WIDTH); ++w)
      if (total % w == 0 && _Cl2Fits(body, w))
        widths.Add(w);

    return widths;
  }

  /// <summary>CEL: 0x00-0x7F that many indices follow; 0x80-0xFF 256 minus it transparent pixels. -1 if the data runs out.</summary>
  private static long _CelPixelCount(ReadOnlySpan<byte> body) {
    long pixels = 0;
    var at = 0;
    while (at < body.Length) {
      var control = body[at++];
      if (control < 0x80) {
        at += control;
        pixels += control;
      } else
        pixels += 256 - control;
    }

    return at == body.Length ? pixels : -1;
  }

  private static bool _CelFits(ReadOnlySpan<byte> body, int width) {
    long position = 0;
    var at = 0;
    while (at < body.Length) {
      var control = body[at++];
      var run = control < 0x80 ? control : 256 - control;
      if (control < 0x80)
        at += control;

      if (position % width + run > width)
        return false;

      position += run;
    }

    return true;
  }

  /// <summary>CL2: 0x01-0x7F transparent; 0x80-0xBE 0xBF minus it copies of one index; 0xBF-0xFF 256 minus it indices.</summary>
  private static long _Cl2PixelCount(ReadOnlySpan<byte> body) {
    long pixels = 0;
    var at = 0;
    while (at < body.Length) {
      var control = body[at++];
      if (control < 0x80)
        pixels += control;
      else if (control <= 0xBE) {
        ++at;
        pixels += 0xBF - control;
      } else {
        at += 256 - control;
        pixels += 256 - control;
      }
    }

    return at == body.Length ? pixels : -1;
  }

  private static bool _Cl2Fits(ReadOnlySpan<byte> body, int width) {
    long position = 0;
    var at = 0;
    while (at < body.Length) {
      var control = body[at++];
      int run;
      if (control < 0x80)
        run = control;
      else if (control <= 0xBE) {
        ++at;
        run = 0xBF - control;
      } else {
        run = 256 - control;
        at += run;
      }

      if (control >= 0x80 && position % width + run > width)
        return false;

      position += run;
    }

    return true;
  }

  /// <summary>Whether the runs make whole lines of the width, within the pixel limit.</summary>
  public static bool FillsLines(ReadOnlySpan<byte> body, int width, bool cl2) {
    var total = cl2 ? _Cl2PixelCount(body) : _CelPixelCount(body);
    return width > 0 && total > 0 && total % width == 0 && total <= MaxPixels && (cl2 ? _Cl2Fits(body, width) : _CelFits(body, width));
  }

  /// <summary>Decodes CEL or CL2 runs at a known width; lines are stored bottom first.</summary>
  public static DiabloFrame Decode(ReadOnlySpan<byte> body, int width, bool cl2) {
    var total = cl2 ? _Cl2PixelCount(body) : _CelPixelCount(body);
    if (total <= 0 || total % width != 0 || total > MaxPixels)
      throw new InvalidDataException("Frame data does not fill whole lines.");

    var height = (int)(total / width);
    var pixels = new byte[total];
    var opaque = new bool[total];
    long position = 0;
    var at = 0;
    while (at < body.Length) {
      var control = body[at++];
      if (!cl2) {
        if (control < 0x80) {
          for (var i = 0; i < control; ++i)
            _Put(pixels, opaque, width, height, position++, body[at++]);
        } else
          position += 256 - control;

        continue;
      }

      if (control < 0x80)
        position += control;
      else if (control <= 0xBE) {
        var value = body[at++];
        for (var i = 0; i < 0xBF - control; ++i)
          _Put(pixels, opaque, width, height, position++, value);
      } else
        for (var i = 0; i < 256 - control; ++i)
          _Put(pixels, opaque, width, height, position++, body[at++]);
    }

    return new(width, height, pixels, opaque);
  }

  /// <summary>Stores the pixel at a bottom-up stream position into top-down rows.</summary>
  private static void _Put(byte[] pixels, bool[] opaque, int width, int height, long position, byte value) {
    var row = height - 1 - (int)(position / width);
    var index = row * width + (int)(position % width);
    pixels[index] = value;
    opaque[index] = true;
  }

  /// <summary>The level tile type a frame's size and padding say it has, or null for an ordinary frame.</summary>
  public static DiabloLevelFrameType? LevelTypeOf(ReadOnlySpan<byte> frame) {
    switch (frame.Length) {
      case _SQUARE_SIZE:
        return DiabloLevelFrameType.Square;
      case _TRIANGLE_SIZE:
      case _TRAPEZOID_SIZE:
        var trapezoid = frame.Length == _TRAPEZOID_SIZE;
        if (_PaddingIsZero(frame, left: true))
          return trapezoid ? DiabloLevelFrameType.LeftTrapezoid : DiabloLevelFrameType.LeftTriangle;
        if (_PaddingIsZero(frame, left: false))
          return trapezoid ? DiabloLevelFrameType.RightTrapezoid : DiabloLevelFrameType.RightTriangle;
        return null;
      default:
        return null;
    }
  }

  /// <summary>Opaque pixels on line <paramref name="line"/> (0 = bottom) of a triangle or trapezoid.</summary>
  private static int _LineWidth(int line, bool trapezoid)
    => line < 16 ? 2 * (line + 1) : trapezoid ? _TILE : _TILE - 2 * (line - 15);

  /// <summary>Lines of 2 mod 4 pixels carry two zero bytes, before the pixels when the transparent side is left.</summary>
  private static bool _PaddingIsZero(ReadOnlySpan<byte> frame, bool left) {
    var trapezoid = frame.Length == _TRAPEZOID_SIZE;
    var at = 0;
    for (var line = 0; line < _TILE; ++line) {
      var width = _LineWidth(line, trapezoid);
      var padded = width % 4 == 2;
      if (padded && left) {
        if (frame[at] != 0 || frame[at + 1] != 0)
          return false;
        at += 2;
      }

      at += width;
      if (padded && !left) {
        if (frame[at] != 0 || frame[at + 1] != 0)
          return false;
        at += 2;
      }
    }

    return at == frame.Length;
  }

  /// <summary>Decodes a level tile frame of a special type into 32x32.</summary>
  public static DiabloFrame DecodeLevel(ReadOnlySpan<byte> frame, DiabloLevelFrameType type) {
    var pixels = new byte[_TILE * _TILE];
    var opaque = new bool[_TILE * _TILE];
    if (type == DiabloLevelFrameType.Square) {
      for (var line = 0; line < _TILE; ++line)
        for (var x = 0; x < _TILE; ++x) {
          var index = (_TILE - 1 - line) * _TILE + x;
          pixels[index] = frame[line * _TILE + x];
          opaque[index] = true;
        }

      return new(_TILE, _TILE, pixels, opaque, type);
    }

    var trapezoid = type is DiabloLevelFrameType.LeftTrapezoid or DiabloLevelFrameType.RightTrapezoid;
    var left = type is DiabloLevelFrameType.LeftTriangle or DiabloLevelFrameType.LeftTrapezoid;
    var at = 0;
    for (var line = 0; line < _TILE; ++line) {
      var width = _LineWidth(line, trapezoid);
      var padded = width % 4 == 2;
      if (padded && left)
        at += 2;

      var x0 = left ? _TILE - width : 0;
      var row = (_TILE - 1 - line) * _TILE;
      for (var x = 0; x < width; ++x) {
        pixels[row + x0 + x] = frame[at++];
        opaque[row + x0 + x] = true;
      }

      if (padded && !left)
        at += 2;
    }

    return new(_TILE, _TILE, pixels, opaque, type);
  }

  /// <summary>The size a level tile frame of this type has, or 0 for type 1, whose size varies.</summary>
  public static int LevelFrameSize(DiabloLevelFrameType type) => type switch {
    DiabloLevelFrameType.Square => _SQUARE_SIZE,
    DiabloLevelFrameType.LeftTriangle or DiabloLevelFrameType.RightTriangle => _TRIANGLE_SIZE,
    DiabloLevelFrameType.LeftTrapezoid or DiabloLevelFrameType.RightTrapezoid => _TRAPEZOID_SIZE,
    _ => 0,
  };

  /// <summary>Whether a 32x32 frame's drawn pixels are exactly the shape of the level type.</summary>
  public static bool FitsLevelType(DiabloFrame frame, DiabloLevelFrameType type) {
    if (frame.Width != _TILE || frame.Height != _TILE)
      return false;

    if (type == DiabloLevelFrameType.Transparent)
      return true;

    var trapezoid = type is DiabloLevelFrameType.LeftTrapezoid or DiabloLevelFrameType.RightTrapezoid;
    var left = type is DiabloLevelFrameType.LeftTriangle or DiabloLevelFrameType.LeftTrapezoid;
    for (var line = 0; line < _TILE; ++line) {
      var width = type == DiabloLevelFrameType.Square ? _TILE : _LineWidth(line, trapezoid);
      var x0 = left ? _TILE - width : 0;
      var row = (_TILE - 1 - line) * _TILE;
      for (var x = 0; x < _TILE; ++x)
        if (frame.Opaque[row + x] != (x >= x0 && x < x0 + width))
          return false;
    }

    return true;
  }

  /// <summary>
  /// Encodes a level tile frame without a frame header: in its own type when its drawn pixels have
  /// that type's shape, else as type 1 (CEL runs, zero-padded to four bytes).
  /// </summary>
  /// <returns>The bytes and the type they were written in.</returns>
  public static (byte[] Bytes, DiabloLevelFrameType Type) EncodeLevel(DiabloFrame frame) {
    var type = frame.LevelType is { } own && FitsLevelType(frame, own) ? own : DiabloLevelFrameType.Transparent;
    if (type == DiabloLevelFrameType.Transparent) {
      // The games pad type-1 frames with zero bytes (empty opaque runs) to a multiple of four.
      using var output = new MemoryStream();
      EncodeCel(output, frame);
      while (output.Length % 4 != 0)
        output.WriteByte(0);

      return (output.ToArray(), type);
    }

    var bytes = new byte[LevelFrameSize(type)];
    if (type == DiabloLevelFrameType.Square) {
      for (var line = 0; line < _TILE; ++line)
        frame.Pixels.AsSpan((_TILE - 1 - line) * _TILE, _TILE).CopyTo(bytes.AsSpan(line * _TILE));

      return (bytes, type);
    }

    var trapezoid = type is DiabloLevelFrameType.LeftTrapezoid or DiabloLevelFrameType.RightTrapezoid;
    var left = type is DiabloLevelFrameType.LeftTriangle or DiabloLevelFrameType.LeftTrapezoid;
    var at = 0;
    for (var line = 0; line < _TILE; ++line) {
      var width = _LineWidth(line, trapezoid);
      var padded = width % 4 == 2;
      if (padded && left)
        at += 2;

      frame.Pixels.AsSpan((_TILE - 1 - line) * _TILE + (left ? _TILE - width : 0), width).CopyTo(bytes.AsSpan(at));
      at += width;
      if (padded && !left)
        at += 2;
    }

    return (bytes, type);
  }

  /// <summary>Encodes a frame as CEL runs, lines bottom first, every run inside its line.</summary>
  public static void EncodeCel(Stream output, DiabloFrame frame) {
    for (var row = frame.Height - 1; row >= 0; --row) {
      var x = 0;
      while (x < frame.Width) {
        var index = row * frame.Width + x;
        var drawn = frame.Opaque[index];
        var run = 1;
        while (x + run < frame.Width && frame.Opaque[index + run] == drawn && run < (drawn ? 0x7F : 0x80))
          ++run;

        if (drawn) {
          output.WriteByte((byte)run);
          output.Write(frame.Pixels, index, run);
        } else
          output.WriteByte((byte)(256 - run));

        x += run;
      }
    }
  }

  /// <summary>Encodes a frame as CL2 commands, lines bottom first; fills for three or more equal indices.</summary>
  public static void EncodeCl2(Stream output, DiabloFrame frame) {
    for (var row = frame.Height - 1; row >= 0; --row) {
      var x = 0;
      while (x < frame.Width) {
        var index = row * frame.Width + x;
        if (!frame.Opaque[index]) {
          var gap = 1;
          while (x + gap < frame.Width && !frame.Opaque[index + gap] && gap < 0x7F)
            ++gap;

          output.WriteByte((byte)gap);
          x += gap;
          continue;
        }

        var same = 1;
        while (x + same < frame.Width && frame.Opaque[index + same] && frame.Pixels[index + same] == frame.Pixels[index] && same < 0x3F)
          ++same;

        if (same >= 3) {
          output.WriteByte((byte)(0xBF - same));
          output.WriteByte(frame.Pixels[index]);
          x += same;
          continue;
        }

        // Literals up to the next transparent pixel or run of three equal ones.
        var literal = 1;
        while (x + literal < frame.Width && literal < 0x41 && frame.Opaque[index + literal]
               && !(x + literal + 2 < frame.Width && frame.Opaque[index + literal + 1] && frame.Opaque[index + literal + 2]
                    && frame.Pixels[index + literal] == frame.Pixels[index + literal + 1] && frame.Pixels[index + literal] == frame.Pixels[index + literal + 2]))
          ++literal;

        output.WriteByte((byte)(256 - literal));
        output.Write(frame.Pixels, index, literal);
        x += literal;
      }
    }
  }

  /// <summary>
  /// One frame with its five-word header: offsets of the 32-line blocks from the bottom, 0 where the
  /// frame has no such block. Every line is encoded on its own, so each block starts a command.
  /// </summary>
  public static byte[] EncodeWithHeader(DiabloFrame frame, bool cl2) {
    using var output = new MemoryStream();
    output.Write(new byte[FrameHeaderSize]);
    var offsets = new ushort[5];
    for (var block = 0; block < 5; ++block) {
      var firstLine = block * BlockLines;
      if (firstLine >= frame.Height)
        break;

      if (output.Length > ushort.MaxValue)
        throw new ArgumentException("A frame's 32-line blocks must start within 64 KiB of it.");

      offsets[block] = (ushort)output.Length;
      var lines = Math.Min(BlockLines, frame.Height - firstLine);
      // A slice of the frame: rows counted from the top for this block of bottom-up lines.
      var top = frame.Height - firstLine - lines;
      var slice = new DiabloFrame(frame.Width, lines, frame.Pixels[(top * frame.Width)..((top + lines) * frame.Width)], frame.Opaque[(top * frame.Width)..((top + lines) * frame.Width)]);
      if (cl2)
        EncodeCl2(output, slice);
      else
        EncodeCel(output, slice);
    }

    if (frame.Height > 5 * BlockLines) {
      // Lines past the fifth block have no header word; they follow it.
      var lines = frame.Height - 5 * BlockLines;
      var slice = new DiabloFrame(frame.Width, lines, frame.Pixels[..(lines * frame.Width)], frame.Opaque[..(lines * frame.Width)]);
      if (cl2)
        EncodeCl2(output, slice);
      else
        EncodeCel(output, slice);
    }

    var bytes = output.ToArray();
    for (var i = 0; i < 5; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * i), offsets[i]);

    return bytes;
  }

  /// <summary>A frame table (count, offsets, end) followed by the frames.</summary>
  public static byte[] WriteTable(IReadOnlyList<byte[]> frames) {
    var tableSize = 8 + 4 * frames.Count;
    long total = tableSize;
    foreach (var frame in frames)
      total += frame.Length;

    if (total > int.MaxValue)
      throw new ArgumentException("Frames exceed 2 GiB.");

    var result = new byte[total];
    BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)frames.Count);
    var at = tableSize;
    for (var i = 0; i < frames.Count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 + 4 * i), (uint)at);
      frames[i].CopyTo(result, at);
      at += frames[i].Length;
    }

    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 + 4 * frames.Count), (uint)at);
    return result;
  }

  /// <summary>Group offsets, then each group's table.</summary>
  public static byte[] WriteGroups(IReadOnlyList<byte[]> tables) {
    var listSize = 4 * tables.Count;
    long total = listSize;
    foreach (var table in tables)
      total += table.Length;

    if (total > int.MaxValue)
      throw new ArgumentException("Groups exceed 2 GiB.");

    var result = new byte[total];
    var at = listSize;
    for (var i = 0; i < tables.Count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 * i), (uint)at);
      tables[i].CopyTo(result, at);
      at += tables[i].Length;
    }

    return result;
  }
}
