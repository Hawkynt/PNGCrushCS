using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.PhotoMotion;

/// <summary>The picture codings of PhotoMotion films, in both directions. All but the raw one draw over the picture before.</summary>
/// <remarks>
/// The decoders of types 2, 5, 8 and 12 to 15 are converted from FFmpeg's <c>libavcodec/mmvideo.c</c> (Peter Ross, 2006 and 2008;
/// LGPL-2.1-or-later); see <c>SPEC.md</c>. A cell is one pixel, two side by side, or two by two.
/// </remarks>
internal static class PhotoMotionPicture {

  /// <summary>The pictures are shown in VGA mode 13h.</summary>
  public const int MaximumWidth = 320, MaximumHeight = 200;

  private const int _LARGEST_SIDE = 2048;
  private const int _LONGEST_RUN = 129;
  private const int _MOST_MASKS = 127;

  public static (int Width, int Height) SizeOf(MediaStreamInfo stream)
    => stream is { Width: > 0 and <= _LARGEST_SIDE, Height: > 0 and <= _LARGEST_SIDE } && ((stream.Width | stream.Height) & 1) == 0
      ? (stream.Width, stream.Height)
      : throw new NotSupportedException($"PhotoMotion pictures have even sides of at most {_LARGEST_SIDE} pixels, not {stream.Width}x{stream.Height}.");

  /// <summary>Draws one coded picture over <paramref name="pixels"/>.</summary>
  public static void Decode(ushort type, ReadOnlySpan<byte> data, Span<byte> pixels, int width) {
    var (cellWidth, cellHeight) = _CellOf(type);
    switch (type) {
      case PhotoMotionChunk.Raw:
        if (data.Length < pixels.Length)
          throw _Short("raw picture");
        data[..pixels.Length].CopyTo(pixels);
        break;
      case PhotoMotionChunk.Masked:
        _DecodeMasked(data, pixels, width);
        break;
      case PhotoMotionChunk.Strips or PhotoMotionChunk.StripsHalfWidth or PhotoMotionChunk.StripsHalfSize:
        _DecodeStrips(data, pixels, width, cellWidth, cellHeight);
        break;
      default:
        _DecodeRuns(data, pixels, width, cellWidth, cellHeight);
        break;
    }
  }

  /// <summary>Codes a picture in the shortest way that says it exactly, drawn over <paramref name="previous"/> unless that is empty.</summary>
  public static (ushort Type, byte[] Data) Encode(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous, int width) {
    var best = (Type: PhotoMotionChunk.Raw, Data: (byte[]?)null);
    foreach (var type in (ReadOnlySpan<ushort>)[
      PhotoMotionChunk.Strips, PhotoMotionChunk.Runs, PhotoMotionChunk.StripsHalfWidth,
      PhotoMotionChunk.RunsHalfWidth, PhotoMotionChunk.StripsHalfSize, PhotoMotionChunk.RunsHalfSize,
    ]) {
      var (cellWidth, cellHeight) = _CellOf(type);
      var coded = type is PhotoMotionChunk.Strips or PhotoMotionChunk.StripsHalfWidth or PhotoMotionChunk.StripsHalfSize
        ? _EncodeStrips(pixels, previous, width, cellWidth, cellHeight)
        : _EncodeRuns(pixels, previous, width, cellWidth, cellHeight);
      if (coded != null && coded.Length < (best.Data?.Length ?? pixels.Length))
        best = (type, coded);
    }

    return (best.Type, best.Data ?? pixels.ToArray());
  }

  private static (int Width, int Height) _CellOf(ushort type) => type switch {
    PhotoMotionChunk.RunsHalfWidth or PhotoMotionChunk.StripsHalfWidth => (2, 1),
    PhotoMotionChunk.RunsHalfSize or PhotoMotionChunk.StripsHalfSize => (2, 2),
    _ => (1, 1),
  };

  /// <summary>A mask for the whole picture, a bit for each pixel, every row starting a new byte; then a colour for each bit set.</summary>
  private static void _DecodeMasked(ReadOnlySpan<byte> data, Span<byte> pixels, int width) {
    var stride = (width + 7) / 8;
    var height = pixels.Length / width;
    if (data.Length < stride * height)
      throw _Short("mask");

    var colors = data[(stride * height)..];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        if ((data[y * stride + x / 8] & 0x80 >> (x & 7)) == 0)
          continue;
        if (colors.IsEmpty)
          throw _Short("masked picture");
        pixels[y * width + x] = colors[0];
        colors = colors[1..];
      }
  }

  private static void _DecodeStrips(ReadOnlySpan<byte> data, Span<byte> pixels, int width, int cellWidth, int cellHeight) {
    if (data.Length < 2)
      throw _Short("offset of the colours");
    var offset = BinaryPrimitives.ReadUInt16LittleEndian(data);
    data = data[2..];
    if (data.Length < offset)
      throw _Short("list of strips");

    var strips = data[..offset];
    var colors = data[offset..];
    var height = pixels.Length / width;
    for (var y = 0; !strips.IsEmpty && y + cellHeight <= height;) {
      if (strips.Length < 2)
        throw _Short("strip");
      var count = strips[0] & 0x7F;
      var x = strips[1] | (strips[0] & 0x80) << 1;
      strips = strips[2..];
      if (count == 0) {
        y += x;
        continue;
      }

      if (strips.Length < count)
        throw _Short("strip");
      foreach (var mask in strips[..count])
        for (var bit = 0x80; bit != 0; bit >>= 1, x += cellWidth) {
          // Mask bits past the right edge have no colour.
          if ((mask & bit) == 0 || x + cellWidth > width)
            continue;
          if (colors.IsEmpty)
            throw _Short("strip's colours");
          _Fill(pixels, width, x, y, cellWidth, cellHeight, colors[0]);
          colors = colors[1..];
        }

      strips = strips[count..];
      y += cellHeight;
    }
  }

  private static void _DecodeRuns(ReadOnlySpan<byte> data, Span<byte> pixels, int width, int cellWidth, int cellHeight) {
    var height = pixels.Length / width;
    for (int x = 0, y = 0; !data.IsEmpty && y < height;) {
      var color = data[0];
      var length = cellWidth;
      data = data[1..];
      if (color < 0x80) {
        if (data.IsEmpty)
          throw _Short("run");
        length *= color + 2;
        color = data[0];
        data = data[1..];
      }

      if (length > width - x)
        throw new InvalidDataException($"A PhotoMotion run of {length} pixels at {x},{y} leaves the row.");
      if (color != 0)
        _Fill(pixels, width, x, y, length, Math.Min(cellHeight, height - y), color);
      x += length;
      if (x < width)
        continue;
      x = 0;
      y += cellHeight;
    }
  }

  private static byte[]? _EncodeStrips(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous, int width, int cellWidth, int cellHeight) {
    if (previous.IsEmpty)
      return null;

    var height = pixels.Length / width;
    List<byte> strips = [], colors = [];
    var skipped = 0;
    Span<byte> masks = stackalloc byte[_MOST_MASKS];
    for (var y = 0; y < height; y += cellHeight) {
      masks.Clear();
      var (start, count) = (-1, 0);
      for (var x = 0; x < width; x += cellWidth) {
        if (!_Differs(pixels, previous, width, x, y, cellWidth, cellHeight))
          continue;
        if (!_IsOneColor(pixels, width, x, y, cellWidth, cellHeight))
          return null;
        if (start < 0)
          // Starting no further right than 255 spares the ninth bit, which not every player knows.
          start = Math.Min(x, 256 - cellWidth);
        var cell = (x - start) / cellWidth;
        if (cell / 8 >= _MOST_MASKS)
          return null;
        masks[cell / 8] |= (byte)(0x80 >> (cell & 7));
        count = cell / 8 + 1;
        colors.Add(pixels[y * width + x]);
      }

      if (count == 0) {
        skipped += cellHeight;
        continue;
      }

      _Skip(strips, skipped);
      skipped = 0;
      strips.Add((byte)count);
      strips.Add((byte)start);
      foreach (var mask in masks[..count])
        strips.Add(mask);
    }

    _Skip(strips, skipped);
    if (strips.Count > ushort.MaxValue)
      return null;
    var result = new byte[2 + strips.Count + colors.Count];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)strips.Count);
    strips.CopyTo(result, 2);
    colors.CopyTo(result, 2 + strips.Count);
    return result;
  }

  private static void _Skip(List<byte> strips, int rows) {
    for (; rows > 0; rows -= byte.MaxValue) {
      strips.Add(0);
      strips.Add((byte)Math.Min(rows, byte.MaxValue));
    }
  }

  /// <summary>Colours from 128 on may stand alone; the others need a neighbour of their colour, and colour 0 leaves what was there.</summary>
  private static byte[]? _EncodeRuns(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous, int width, int cellWidth, int cellHeight) {
    var height = pixels.Length / width;
    var result = new List<byte>();
    for (var y = 0; y < height; y += cellHeight)
      for (var x = 0; x < width;) {
        var kept = 0;
        for (var at = x; !previous.IsEmpty && at < width && kept < _LONGEST_RUN && !_Differs(pixels, previous, width, at, y, cellWidth, cellHeight); at += cellWidth)
          ++kept;

        var color = pixels[y * width + x];
        var same = 0;
        for (var at = x; color != 0 && at < width && same < _LONGEST_RUN && pixels[y * width + at] == color && _IsOneColor(pixels, width, at, y, cellWidth, cellHeight); at += cellWidth)
          ++same;

        if (kept >= 2 && kept >= same) {
          result.Add((byte)(kept - 2));
          result.Add(0);
          x += kept * cellWidth;
        } else if (same >= 2) {
          result.Add((byte)(same - 2));
          result.Add(color);
          x += same * cellWidth;
        } else if (same == 1 && color >= 0x80) {
          result.Add(color);
          x += cellWidth;
        } else
          return null;
      }

    return [.. result];
  }

  private static void _Fill(Span<byte> pixels, int width, int x, int y, int columns, int rows, byte color) {
    for (var row = 0; row < rows; ++row)
      pixels.Slice((y + row) * width + x, columns).Fill(color);
  }

  private static bool _Differs(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous, int width, int x, int y, int columns, int rows) {
    for (var row = 0; row < rows; ++row)
      for (var at = (y + row) * width + x; at < (y + row) * width + x + columns; ++at)
        if (pixels[at] != previous[at])
          return true;
    return false;
  }

  private static bool _IsOneColor(ReadOnlySpan<byte> pixels, int width, int x, int y, int columns, int rows) {
    var color = pixels[y * width + x];
    for (var row = 0; row < rows; ++row)
      if (pixels.Slice((y + row) * width + x, columns).ContainsAnyExcept(color))
        return false;
    return true;
  }

  private static InvalidDataException _Short(string what) => new($"A PhotoMotion picture ends within its {what}.");
}
