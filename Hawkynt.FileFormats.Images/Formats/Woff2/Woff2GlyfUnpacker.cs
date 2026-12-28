using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Woff2;

/// <summary>The tables put together again from the packed outlines, and the left edge of each glyph.</summary>
internal sealed record Woff2Outlines(byte[] Glyf, byte[] Loca, short[] LeftEdges);

/// <summary>Puts <c>glyf</c> and <c>loca</c> together from their packed form; converted from <c>woff2_dec.cc</c>.</summary>
internal static class Woff2GlyfUnpacker {

  public static Woff2Outlines Unpack(ReadOnlySpan<byte> packed, uint locaLength) {
    var header = new Woff2Cursor(packed);
    header.U16();
    var options = header.U16();
    var count = header.U16();
    var longOffsets = header.U16() != 0;
    var expected = (count + 1) * (longOffsets ? 4 : 2);
    if (locaLength != expected)
      throw new InvalidDataException($"The loca table of {count} glyphs takes {expected} bytes, and {locaLength} are stated.");

    Span<uint> sizes = stackalloc uint[Woff2Glyf.Streams];
    foreach (ref var size in sizes)
      size = header.U32();

    var contourCounts = new Woff2Cursor(header.Take(sizes[0]));
    var pointCounts = new Woff2Cursor(header.Take(sizes[1]));
    var flags = new Woff2Cursor(header.Take(sizes[2]));
    var coordinates = new Woff2Cursor(header.Take(sizes[3]));
    var composites = new Woff2Cursor(header.Take(sizes[4]));
    var boxes = new Woff2Cursor(header.Take(sizes[5]));
    var instructions = new Woff2Cursor(header.Take(sizes[6]));
    var overlaps = (options & Woff2Glyf.OverlapBitmap) != 0 ? header.Take((uint)(count + 7) >> 3) : default;
    var hasBox = boxes.Take((uint)Woff2Glyf.BoxBitmapSize(count));

    var glyf = new List<byte>(packed.Length + packed.Length / 2);
    var offsets = new int[count + 1];
    var leftEdges = new short[count];
    var ends = new List<int>();
    var points = new List<Woff2Point>();
    for (var i = 0; i < count; ++i) {
      offsets[i] = glyf.Count;
      var contours = contourCounts.U16();
      var boxed = _Bit(hasBox, i);
      switch (contours) {
        case 0:
          if (boxed)
            throw new InvalidDataException($"Glyph {i} is empty and has a bounding box.");
          continue;

        case 0xFFFF:
          if (!boxed)
            throw new InvalidDataException($"Glyph {i} is made of others and has no bounding box.");

          glyf.U16(contours);
          glyf.Bytes(boxes.Take(8));
          glyf.Bytes(Woff2Glyf.Components(ref composites, out var hasInstructions));
          if (hasInstructions)
            _Instructions(glyf, ref coordinates, ref instructions);
          break;

        case > 0x7FFF:
          throw new InvalidDataException($"Glyph {i} has {contours} contours, more than a glyph holds.");

        default:
          ends.Clear();
          var total = 0;
          for (var j = 0; j < contours; ++j) {
            total += pointCounts.Short255();
            ends.Add(total - 1);
          }

          if (total > ushort.MaxValue + 1)
            throw new InvalidDataException($"Glyph {i} has {total} points, more than a glyph holds.");

          _Points(flags.Take((uint)total), ref coordinates, points);
          glyf.U16(contours);
          if (boxed)
            glyf.Bytes(boxes.Take(8));
          else
            _Box(glyf, points);

          foreach (var end in ends)
            glyf.U16(end);

          _Instructions(glyf, ref coordinates, ref instructions);
          _Store(glyf, points, !overlaps.IsEmpty && _Bit(overlaps, i));
          break;
      }

      leftEdges[i] = (short)((glyf[offsets[i] + 2] << 8) | glyf[offsets[i] + 3]);
      while ((glyf.Count & 3) != 0)
        glyf.Add(0);
    }

    offsets[count] = glyf.Count;
    return new([.. glyf], _Loca(offsets, longOffsets), leftEdges);
  }

  private static bool _Bit(ReadOnlySpan<byte> bitmap, int index) => (bitmap[index >> 3] & (0x80 >> (index & 7))) != 0;

  private static void _Instructions(List<byte> glyf, ref Woff2Cursor lengths, ref Woff2Cursor instructions) {
    var length = lengths.Short255();
    glyf.U16(length);
    glyf.Bytes(instructions.Take(length));
  }

  /// <summary>Reads the points of a glyph: a flag for each says how many bytes its two steps take, and their signs.</summary>
  private static void _Points(ReadOnlySpan<byte> flags, ref Woff2Cursor source, List<Woff2Point> points) {
    static int Signed(int flag, int value) => (flag & 1) != 0 ? value : -value;

    points.Clear();
    int x = 0, y = 0;
    foreach (var mark in flags) {
      var flag = mark & 0x7F;
      int first = source.Byte();
      int dx, dy;
      switch (flag) {
        case < 10:
          dx = 0;
          dy = Signed(flag, ((flag & 14) << 7) + first);
          break;
        case < 20:
          dx = Signed(flag, (((flag - 10) & 14) << 7) + first);
          dy = 0;
          break;
        case < 84: {
          var code = flag - 20;
          dx = Signed(flag, 1 + (code & 0x30) + (first >> 4));
          dy = Signed(flag >> 1, 1 + ((code & 0x0C) << 2) + (first & 0x0F));
          break;
        }
        case < 120: {
          var code = flag - 84;
          dx = Signed(flag, 1 + (code / 12 << 8) + first);
          dy = Signed(flag >> 1, 1 + (code % 12 >> 2 << 8) + source.Byte());
          break;
        }
        case < 124: {
          int second = source.Byte();
          dx = Signed(flag, (first << 4) + (second >> 4));
          dy = Signed(flag >> 1, ((second & 0x0F) << 8) + source.Byte());
          break;
        }
        default:
          dx = Signed(flag, (first << 8) + source.Byte());
          dy = Signed(flag >> 1, source.U16());
          break;
      }

      points.Add(new(x += dx, y += dy, mark < 0x80));
    }
  }

  /// <summary>Writes the bounding box of the points, control points included.</summary>
  private static void _Box(List<byte> glyf, List<Woff2Point> points) {
    var (left, bottom, right, top) = Woff2GlyfPacker.Box(points);
    glyf.U16(left);
    glyf.U16(bottom);
    glyf.U16(right);
    glyf.U16(top);
  }

  /// <summary>Writes flags and coordinates, each in the shortest way and equal flags as a run.</summary>
  private static void _Store(List<byte> glyf, List<Woff2Point> points, bool overlap) {
    int last = -1, repeats = 0, x = 0, y = 0;
    foreach (var point in points) {
      var flag = (point.OnCurve ? Woff2Glyf.OnCurve : 0)
                 | (overlap && last < 0 ? Woff2Glyf.Overlap : 0)
                 | _Flag(point.X - x, Woff2Glyf.XShort, Woff2Glyf.XSameOrPositive)
                 | _Flag(point.Y - y, Woff2Glyf.YShort, Woff2Glyf.YSameOrPositive);
      if (flag == last && repeats != byte.MaxValue) {
        // The flag itself is the last byte as long as the run has no count yet.
        glyf[^1] |= Woff2Glyf.Repeat;
        ++repeats;
      } else {
        if (repeats != 0)
          glyf.Add((byte)repeats);

        glyf.Add((byte)flag);
        repeats = 0;
      }

      (x, y, last) = (point.X, point.Y, flag);
    }

    if (repeats != 0)
      glyf.Add((byte)repeats);

    x = 0;
    foreach (var point in points) {
      _Step(glyf, point.X - x);
      x = point.X;
    }

    y = 0;
    foreach (var point in points) {
      _Step(glyf, point.Y - y);
      y = point.Y;
    }
  }

  private static int _Flag(int step, int isShort, int sameOrPositive) => step switch {
    0 => sameOrPositive,
    > 0 and < 256 => isShort | sameOrPositive,
    > -256 and < 0 => isShort,
    _ => 0,
  };

  private static void _Step(List<byte> glyf, int step) {
    if (step == 0)
      return;

    if (step is > -256 and < 256)
      glyf.Add((byte)Math.Abs(step));
    else
      glyf.U16(step);
  }

  private static byte[] _Loca(int[] offsets, bool longOffsets) {
    if (!longOffsets && offsets[^1] > ushort.MaxValue * 2)
      throw new InvalidDataException($"The glyphs take {offsets[^1]} bytes, more than short offsets reach.");

    var loca = new byte[offsets.Length * (longOffsets ? 4 : 2)];
    for (var i = 0; i < offsets.Length; ++i)
      if (longOffsets)
        BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(i * 4), offsets[i]);
      else
        BinaryPrimitives.WriteUInt16BigEndian(loca.AsSpan(i * 2), (ushort)(offsets[i] >> 1));

    return loca;
  }
}
