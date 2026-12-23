using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.DoomPicture;

/// <summary>Writes Doom pictures; identical columns are stored once.</summary>
public static class DoomPictureWriter {

  /// <summary>The <c>topdelta</c> of the empty post that starts and extends tall columns; 255 ends a column.</summary>
  private const byte _TALL_MARKER = 254;

  /// <summary>Pixels in one post; its length is a byte.</summary>
  private const int _MAX_POST = 255;

  public static byte[] ToBytes(DoomPictureFile file) {
    var width = file.Width;
    var height = file.Height;
    if (width is < 1 or > DoomPictureFile.MaxDimension || height is < 1 or > DoomPictureFile.MaxDimension)
      throw new ArgumentException($"A Doom picture is 1 to {DoomPictureFile.MaxDimension} pixels each way.", nameof(file));

    if (file.Pixels == null || file.Opaque == null || file.Pixels.Length < width * height || file.Opaque.Length < width * height)
      throw new ArgumentException("Pixel data does not cover the picture.", nameof(file));

    var tableEnd = DoomPictureFile.HeaderSize + 4 * width;
    using var output = new MemoryStream();
    output.Write(new byte[tableEnd]);
    var offsets = new uint[width];
    var seen = new Dictionary<string, uint>();
    using var column = new MemoryStream();
    for (var x = 0; x < width; ++x) {
      column.SetLength(0);
      _WriteColumn(column, file, x);
      var bytes = column.ToArray();
      var key = Convert.ToBase64String(bytes);
      if (!seen.TryGetValue(key, out var offset)) {
        offset = (uint)output.Length;
        seen[key] = offset;
        output.Write(bytes);
      }

      offsets[x] = offset;
    }

    var result = output.ToArray();
    var span = result.AsSpan();
    BinaryPrimitives.WriteInt16LittleEndian(span, (short)width);
    BinaryPrimitives.WriteInt16LittleEndian(span[2..], (short)height);
    BinaryPrimitives.WriteInt16LittleEndian(span[4..], (short)Math.Clamp(file.LeftOffset, short.MinValue, short.MaxValue));
    BinaryPrimitives.WriteInt16LittleEndian(span[6..], (short)Math.Clamp(file.TopOffset, short.MinValue, short.MaxValue));
    for (var x = 0; x < width; ++x)
      BinaryPrimitives.WriteUInt32LittleEndian(span[(DoomPictureFile.HeaderSize + 4 * x)..], offsets[x]);

    return result;
  }

  private static void _WriteColumn(Stream output, DoomPictureFile file, int x) {
    var width = file.Width;
    var top = -1;
    var y = 0;
    while (y < file.Height) {
      if (!file.Opaque[y * width + x]) {
        ++y;
        continue;
      }

      var start = y;
      while (y < file.Height && y - start < _MAX_POST && file.Opaque[y * width + x])
        ++y;

      top = _WritePostStart(output, top, start, y - start);
      output.WriteByte(file.Pixels[start * width + x]);
      for (var i = start; i < y; ++i)
        output.WriteByte(file.Pixels[i * width + x]);

      output.WriteByte(file.Pixels[(y - 1) * width + x]);
    }

    output.WriteByte(DoomPictureReader.EndOfColumn);
  }

  /// <summary>
  /// Writes <c>topdelta</c> and length for a post at <paramref name="row"/>. Rows below 254 are
  /// named directly. From 254 on, the DeePsea convention: an empty post at 254, then deltas from
  /// the previous post's top, with further empty posts of delta 254 where one step is too short.
  /// Posts with pixels never get a <c>topdelta</c> of 254, which DeuTex takes as the empty marker.
  /// </summary>
  private static int _WritePostStart(Stream output, int previous, int row, int length) {
    while (true) {
      if (row < _TALL_MARKER && row > previous) {
        output.WriteByte((byte)row);
        break;
      }

      if (previous >= _TALL_MARKER && row - previous < _TALL_MARKER) {
        output.WriteByte((byte)(row - previous));
        break;
      }

      output.WriteByte(_TALL_MARKER);
      output.WriteByte(0);
      output.WriteByte(0);
      output.WriteByte(0);
      previous = previous < _TALL_MARKER ? _TALL_MARKER : previous + _TALL_MARKER;
    }

    output.WriteByte((byte)length);
    return row;
  }
}
