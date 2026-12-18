using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.StarCraftGrp;

/// <summary>Writes GRP sprite sheets byte for byte as PyMS's <c>GRP.save</c> does, identical frames and rows stored once.</summary>
/// <remarks>Converted from PyMS's <c>GRP.save</c>, <c>image_bounds</c> and <c>RLE</c> encoder (MIT); see THIRD-PARTY-NOTICE.StarCraftGrp.txt.</remarks>
public static class StarCraftGrpWriter {

  private const int _TRANSPARENT_FLAG = 0x80;
  private const int _TRANSPARENT_MAX = 0x7F;
  private const int _REPEAT_FLAG = 0x40;
  private const int _REPEAT_MAX = 0x3F;
  private const int _STATIC_MAX = 0x3F;

  public static byte[] ToBytes(StarCraftGrpFile file) {
    var frames = file.Frames ?? throw new InvalidDataException("A GRP needs frames.");
    if (frames.Count is < 1 or > StarCraftGrpFile.MaxFrames)
      throw new InvalidDataException("A GRP holds between 1 and 2400 frames.");

    if (file.Width is < 1 or > StarCraftGrpFile.MaxSide || file.Height is < 1 or > StarCraftGrpFile.MaxSide)
      throw new InvalidDataException("A GRP canvas is between 1x1 and 256x256.");

    var header = new byte[StarCraftGrpFile.HeaderSize + frames.Count * StarCraftGrpFile.FrameEntrySize];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)frames.Count);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)file.Height);
    var body = new List<byte>();
    var seen = new Dictionary<string, long>();
    for (var f = 0; f < frames.Count; ++f) {
      var frame = frames[f];
      if (frame.X < 0 || frame.Y < 0 || frame.Width < 0 || frame.Height < 0 || frame.X + frame.Width > file.Width || frame.Y + frame.Height > file.Height || frame.Pixels.Length != frame.Width * frame.Height)
        throw new InvalidDataException($"GRP frame {f} does not fit the canvas or hold its box.");

      var entry = header.AsSpan(StarCraftGrpFile.HeaderSize + f * StarCraftGrpFile.FrameEntrySize, StarCraftGrpFile.FrameEntrySize);
      entry[0] = (byte)frame.X;
      entry[1] = (byte)frame.Y;
      entry[2] = (byte)frame.Width;
      entry[3] = (byte)frame.Height;

      // A frame identical to an earlier one, box included, points at that one's data.
      var key = $"{frame.X},{frame.Y},{frame.Width},{frame.Height}:{Convert.ToHexString(frame.Pixels)}";
      if (!seen.TryGetValue(key, out var offset)) {
        offset = header.Length + body.Count;
        seen.Add(key, offset);
        if (file.Uncompressed)
          body.AddRange(frame.Pixels);
        else
          _AppendCompressedFrame(frame, body);
      }

      BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], checked((uint)offset));
    }

    return [.. header, .. body];
  }

  private static void _AppendCompressedFrame(StarCraftGrpFrame frame, List<byte> body) {
    var table = new byte[2 * frame.Height];
    var rows = new List<byte>();
    var seen = new Dictionary<string, int>();
    for (var y = 0; y < frame.Height; ++y) {
      var line = frame.Pixels.AsSpan(y * frame.Width, frame.Width);
      var key = Convert.ToHexString(line);
      if (!seen.TryGetValue(key, out var lineOffset)) {
        lineOffset = table.Length + rows.Count;
        if (lineOffset > ushort.MaxValue)
          throw new InvalidDataException("The frame has too much pixel data for 16-bit row offsets.");

        seen.Add(key, lineOffset);
        CompressLine(line, 0, rows);
      }

      BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(2 * y), (ushort)lineOffset);
    }

    body.AddRange(table);
    body.AddRange(rows);
  }

  /// <summary>The box around everything not transparent, and its pixels; an empty box at the origin when nothing is drawn.</summary>
  public static StarCraftGrpFrame Crop(byte[] canvas, int width, int height, byte transparent = 0) {
    ArgumentNullException.ThrowIfNull(canvas);
    int left = width, top = -1, right = -1, bottom = -1;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        if (canvas[y * width + x] == transparent)
          continue;

        if (top < 0)
          top = y;

        bottom = y + 1;
        left = Math.Min(left, x);
        right = Math.Max(right, x + 1);
      }

    if (top < 0)
      return new(0, 0, 0, 0, []);

    var boxWidth = right - left;
    var pixels = new byte[boxWidth * (bottom - top)];
    for (var y = top; y < bottom; ++y)
      canvas.AsSpan(y * width + left, boxWidth).CopyTo(pixels.AsSpan((y - top) * boxWidth));

    return new(left, top, boxWidth, bottom - top, pixels);
  }

  /// <summary>Run-length encodes one row the way PyMS's <c>RLE.compress_line</c> does.</summary>
  /// <remarks>
  /// Transparent pixels go as transparent runs; three or more equal pixels as a repeat; a pair of
  /// equal pixels as a repeat only where it does not interrupt a literal run of two or more.
  /// </remarks>
  internal static void CompressLine(ReadOnlySpan<byte> line, byte transparent, List<byte> output) {
    if (line.IsEmpty)
      return;

    var last = line[0];
    var repeat = 0;
    var literal = 0;
    for (var x = 0; x < line.Length; ++x) {
      var index = line[x];
      if (index == last)
        ++repeat;
      else {
        if (last == transparent)
          _EncodeTransparent(repeat, output);
        else if (repeat > 1 && literal < 2)
          _EncodeRepeat(last, repeat, output);

        repeat = 1;
      }

      if (repeat > 2 || index == transparent) {
        if (literal > repeat - 1)
          _EncodeLiteral(line[(x - literal)..(x - repeat + 1)], output);

        literal = 0;
      } else
        ++literal;

      last = index;
    }

    if (last == transparent)
      _EncodeTransparent(repeat, output);
    else if (literal > 0 && literal > repeat)
      _EncodeLiteral(line[^literal..], output);
    else if (repeat > 0)
      _EncodeRepeat(last, repeat, output);
  }

  private static void _EncodeTransparent(int count, List<byte> output) {
    for (; count > 0; count -= _TRANSPARENT_MAX)
      output.Add((byte)(_TRANSPARENT_FLAG | Math.Min(_TRANSPARENT_MAX, count)));
  }

  private static void _EncodeRepeat(byte index, int count, List<byte> output) {
    for (; count > 0; count -= _REPEAT_MAX) {
      output.Add((byte)(_REPEAT_FLAG | Math.Min(_REPEAT_MAX, count)));
      output.Add(index);
    }
  }

  private static void _EncodeLiteral(ReadOnlySpan<byte> run, List<byte> output) {
    for (var x = 0; x < run.Length; x += _STATIC_MAX) {
      var part = run[x..Math.Min(run.Length, x + _STATIC_MAX)];
      output.Add((byte)part.Length);
      foreach (var b in part)
        output.Add(b);
    }
  }
}
