using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Woff2;

/// <summary>Takes <c>glyf</c> and <c>loca</c> apart into the streams a WOFF2 file keeps; converted from <c>transform.cc</c> and <c>glyph.cc</c>.</summary>
internal sealed class Woff2GlyfPacker {

  private readonly int _count;
  private readonly bool _longOffsets;
  private readonly List<byte> _contourCounts = [], _pointCounts = [], _flags = [], _coordinates = [], _composites = [], _boxes = [], _instructions = [];
  private readonly byte[] _hasBox, _overlaps;
  private bool _anyOverlap;

  private Woff2GlyfPacker(int count, bool longOffsets) {
    this._count = count;
    this._longOffsets = longOffsets;
    this._hasBox = new byte[Woff2Glyf.BoxBitmapSize(count)];
    this._overlaps = new byte[(count + 7) >> 3];
  }

  /// <summary>Packs all glyphs. Anything in them that would not come out again is refused.</summary>
  /// <param name="longOutput">Whether the offsets are to be long ones when the tables are put together again.</param>
  public static byte[] Pack(ReadOnlySpan<byte> glyf, ReadOnlySpan<byte> loca, int count, bool longOffsets, bool longOutput) {
    var size = longOffsets ? 4 : 2;
    if (loca.Length < (count + 1) * size)
      throw new InvalidDataException($"A loca table for {count} glyphs needs {(count + 1) * size} bytes and this one has {loca.Length}.");

    var packer = new Woff2GlyfPacker(count, longOutput);
    var start = _Offset(loca, 0, longOffsets);
    for (var i = 0; i < count; ++i) {
      var end = _Offset(loca, i + 1, longOffsets);
      if (end < start || end > glyf.Length)
        throw new InvalidDataException($"Glyph {i} is stated from {start} to {end} in a table of {glyf.Length} bytes.");

      packer._Add(i, glyf[(int)start..(int)end]);
      start = end;
    }

    return packer._Assemble();
  }

  /// <summary>The box around points, control points included; nothing at all for none.</summary>
  public static (short Left, short Bottom, short Right, short Top) Box(List<Woff2Point> points) {
    if (points.Count == 0)
      return default;

    int left = points[0].X, right = left, bottom = points[0].Y, top = bottom;
    foreach (var (x, y, _) in points) {
      left = Math.Min(left, x);
      right = Math.Max(right, x);
      bottom = Math.Min(bottom, y);
      top = Math.Max(top, y);
    }

    return ((short)left, (short)bottom, (short)right, (short)top);
  }

  private static long _Offset(ReadOnlySpan<byte> loca, int index, bool longOffsets)
    => longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[(index * 4)..]) : BinaryPrimitives.ReadUInt16BigEndian(loca[(index * 2)..]) * 2L;

  private void _Add(int index, ReadOnlySpan<byte> glyph) {
    if (glyph.IsEmpty) {
      this._contourCounts.U16(0);
      return;
    }

    var source = new Woff2Cursor(glyph);
    var contours = (short)source.U16();
    var box = source.Take(8);
    switch (contours) {
      case 0:
        if (box.IndexOfAnyExcept((byte)0) >= 0)
          throw new InvalidDataException($"Glyph {index} has no contours and a bounding box all the same.");

        this._contourCounts.U16(0);
        break;

      case > 0:
        this._AddSimple(index, ref source, contours, box);
        break;

      case -1:
        this._contourCounts.U16(0xFFFF);
        this._AddBox(index, box);
        this._composites.Bytes(Woff2Glyf.Components(ref source, out var hasInstructions));
        if (hasInstructions)
          this._AddInstructions(source.Take(source.U16()));
        break;

      default:
        throw new InvalidDataException($"Glyph {index} has {contours} contours, which is neither a count nor the mark of a composite.");
    }
  }

  private void _AddSimple(int index, ref Woff2Cursor source, int contours, ReadOnlySpan<byte> box) {
    this._contourCounts.U16(contours);
    var last = -1;
    for (var i = 0; i < contours; ++i) {
      var end = source.U16();
      if (end <= last)
        throw new InvalidDataException($"Contour {i} of glyph {index} ends at point {end}, which is not after the one before it.");

      this._pointCounts.Short255(end - last);
      last = end;
    }

    var instructions = source.Take(source.U16());
    var points = _Points(ref source, last + 1, out var overlap);
    var (left, bottom, right, top) = Box(points);
    Span<byte> expected = stackalloc byte[8];
    BinaryPrimitives.WriteInt16BigEndian(expected, left);
    BinaryPrimitives.WriteInt16BigEndian(expected[2..], bottom);
    BinaryPrimitives.WriteInt16BigEndian(expected[4..], right);
    BinaryPrimitives.WriteInt16BigEndian(expected[6..], top);
    if (!box.SequenceEqual(expected))
      this._AddBox(index, box);

    int x = 0, y = 0;
    foreach (var point in points) {
      this._AddStep(point.X - x, point.Y - y, point.OnCurve);
      (x, y) = (point.X, point.Y);
    }

    this._AddInstructions(instructions);
    if (!overlap)
      return;

    this._anyOverlap = true;
    this._overlaps[index >> 3] |= (byte)(0x80 >> (index & 7));
  }

  private void _AddBox(int index, ReadOnlySpan<byte> box) {
    this._hasBox[index >> 3] |= (byte)(0x80 >> (index & 7));
    this._boxes.Bytes(box);
  }

  /// <summary>The length of the instructions is kept among the coordinates, the instructions among their own kind.</summary>
  private void _AddInstructions(ReadOnlySpan<byte> instructions) {
    this._coordinates.Short255(instructions.Length);
    this._instructions.Bytes(instructions);
  }

  /// <summary>Reads the points of a simple glyph as <c>glyf</c> has them.</summary>
  private static List<Woff2Point> _Points(ref Woff2Cursor source, int count, out bool overlap) {
    var flags = new byte[count];
    for (var i = 0; i < count;) {
      var flag = flags[i++] = source.Byte();
      if ((flag & Woff2Glyf.Repeat) == 0)
        continue;

      for (var repeats = source.Byte(); repeats > 0 && i < count; --repeats)
        flags[i++] = flag;
    }

    var xs = _Coordinates(ref source, flags, Woff2Glyf.XShort, Woff2Glyf.XSameOrPositive);
    var ys = _Coordinates(ref source, flags, Woff2Glyf.YShort, Woff2Glyf.YSameOrPositive);
    var points = new List<Woff2Point>(count);
    for (var i = 0; i < count; ++i)
      points.Add(new(xs[i], ys[i], (flags[i] & Woff2Glyf.OnCurve) != 0));

    overlap = (flags[0] & Woff2Glyf.Overlap) != 0;
    return points;
  }

  private static int[] _Coordinates(ref Woff2Cursor source, byte[] flags, int isShort, int sameOrPositive) {
    var result = new int[flags.Length];
    var value = 0;
    for (var i = 0; i < flags.Length; ++i) {
      var same = (flags[i] & sameOrPositive) != 0;
      if ((flags[i] & isShort) != 0)
        value += same ? source.Byte() : -source.Byte();
      else if (!same)
        value += (short)source.U16();

      result[i] = value;
    }

    return result;
  }

  /// <summary>Stores a step in the shortest of the six forms that holds it.</summary>
  private void _AddStep(int dx, int dy, bool onCurve) {
    int x = Math.Abs(dx), y = Math.Abs(dy);
    int xSign = dx < 0 ? 0 : 1, ySign = dy < 0 ? 0 : 1;
    var signs = xSign + 2 * ySign;
    var data = this._coordinates;
    int flag;
    if (x == 0 && y < 1280) {
      flag = ((y & 0xF00) >> 7) + ySign;
      data.Add((byte)y);
    } else if (y == 0 && x < 1280) {
      flag = 10 + ((x & 0xF00) >> 7) + xSign;
      data.Add((byte)x);
    } else if (x is > 0 and < 65 && y is > 0 and < 65) {
      flag = 20 + ((x - 1) & 0x30) + (((y - 1) & 0x30) >> 2) + signs;
      data.Add((byte)((((x - 1) & 0xF) << 4) | ((y - 1) & 0xF)));
    } else if (x is > 0 and < 769 && y is > 0 and < 769) {
      flag = 84 + 12 * (((x - 1) & 0x300) >> 8) + (((y - 1) & 0x300) >> 6) + signs;
      data.Add((byte)(x - 1));
      data.Add((byte)(y - 1));
    } else if (x < 4096 && y < 4096) {
      flag = 120 + signs;
      data.Add((byte)(x >> 4));
      data.Add((byte)(((x & 0xF) << 4) | (y >> 8)));
      data.Add((byte)y);
    } else {
      flag = 124 + signs;
      data.U16(x);
      data.U16(y);
    }

    this._flags.Add((byte)(flag + (onCurve ? 0 : 0x80)));
  }

  private byte[] _Assemble() {
    var result = new List<byte>();
    result.U16(0);
    result.U16(this._anyOverlap ? Woff2Glyf.OverlapBitmap : 0);
    result.U16(this._count);
    result.U16(this._longOffsets ? 1 : 0);
    this._boxes.InsertRange(0, this._hasBox);
    List<byte>[] streams = [this._contourCounts, this._pointCounts, this._flags, this._coordinates, this._composites, this._boxes, this._instructions];
    foreach (var stream in streams)
      result.U32((uint)stream.Count);
    foreach (var stream in streams)
      result.AddRange(stream);
    if (this._anyOverlap)
      result.AddRange(this._overlaps);

    return [.. result];
  }
}
