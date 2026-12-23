using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.TealPaint;

/// <summary>Turns record bodies into RGB pixels and back, and TealPaint's RLE.</summary>
internal static class TealPaintCodec {

  /// <summary>Bytes one stored row takes at a depth, from the pixels per row each depth stores.</summary>
  internal static int RowBytes(int width, int depth) => depth switch {
    1 => (width + 15) / 16 * 2,
    2 => ((width + 3) & ~3) / 4,
    4 => ((width + 1) & ~1) / 2,
    8 => (width + 1) & ~1,
    16 => ((width + 1) & ~1) * 2,
    _ => throw new InvalidDataException($"TealPaint has no {depth}-bit pictures."),
  };

  /// <summary>The raw body of a record, RLE expanded, exactly as long as its rows.</summary>
  internal static byte[] Unpack(TealPaintRecord record) {
    var length = checked(RowBytes(record.Width, record.Depth) * record.Height);
    var body = record.Body;
    return record.Compression switch {
      0 when body.Length >= length => body[..length].ToArray(),
      0 => throw new InvalidDataException($"TealPaint record body holds {body.Length} bytes; its rows need {length}."),
      1 => Expand(body, length),
      _ => throw new InvalidDataException($"TealPaint record compression {record.Compression} is not known."),
    };
  }

  /// <summary>Expands TealPaint RLE: count = 1 + (c >> 1); odd c repeats one byte, even c copies count bytes.</summary>
  internal static byte[] Expand(ReadOnlySpan<byte> source, int length) {
    var output = new byte[length];
    var at = 0;
    var written = 0;
    while (written < length) {
      if (at >= source.Length)
        throw new InvalidDataException($"TealPaint RLE ends after {written} of {length} bytes.");

      var control = source[at++];
      var count = Math.Min(1 + (control >> 1), length - written);
      if ((control & 1) != 0) {
        if (at >= source.Length)
          throw new InvalidDataException("TealPaint RLE run has no value.");
        output.AsSpan(written, count).Fill(source[at++]);
      } else {
        if (at + count > source.Length)
          throw new InvalidDataException("TealPaint RLE literal is truncated.");
        source.Slice(at, count).CopyTo(output.AsSpan(written));
        at += count;
      }

      written += count;
    }

    return output;
  }

  /// <summary>Packs bytes into TealPaint RLE: runs of three or more repeat, the rest is literal, at most 128 bytes a packet.</summary>
  internal static byte[] Compress(ReadOnlySpan<byte> source) {
    var output = new List<byte>(source.Length / 2);
    var at = 0;
    while (at < source.Length) {
      var run = 1;
      while (at + run < source.Length && run < 128 && source[at + run] == source[at])
        ++run;

      if (run >= 3) {
        output.Add((byte)(((run - 1) << 1) | 1));
        output.Add(source[at]);
        at += run;
        continue;
      }

      var start = at;
      var literal = 0;
      while (at < source.Length && literal < 128) {
        if (at + 2 < source.Length && source[at] == source[at + 1] && source[at] == source[at + 2])
          break;
        ++at;
        ++literal;
      }

      output.Add((byte)((literal - 1) << 1));
      for (var i = start; i < at; ++i)
        output.Add(source[i]);
    }

    return [.. output];
  }

  /// <summary>Decodes one record to RGB, three bytes a pixel, at the record's own size.</summary>
  internal static byte[] Decode(TealPaintRecord record) {
    var width = record.Width;
    var height = record.Height;
    var depth = record.Depth;
    var stride = RowBytes(width, depth);
    var body = Unpack(record);
    var rgb = new byte[checked(width * height * 3)];
    var palette = TealPaintPalette.Rgb;
    for (var y = 0; y < height; ++y) {
      var row = body.AsSpan(y * stride, stride);
      for (var x = 0; x < width; ++x) {
        var to = (y * width + x) * 3;
        switch (depth) {
          case 1: {
            var value = (row[x >> 3] & (0x80 >> (x & 7))) != 0 ? (byte)0 : (byte)255;
            rgb[to] = rgb[to + 1] = rgb[to + 2] = value;
            continue;
          }
          case 16: {
            var c = (row[x * 2] << 8) | row[x * 2 + 1];
            rgb[to] = (byte)((c >> 8) & 0xF8);
            rgb[to + 1] = (byte)((c >> 3) & 0xFC);
            rgb[to + 2] = (byte)((c << 3) & 0xF8);
            continue;
          }
        }

        var index = depth switch {
          2 => TealPaintPalette.Remap2[(row[x >> 2] >> (6 - ((x & 3) << 1))) & 3],
          4 => TealPaintPalette.Remap4[(row[x >> 1] >> ((x & 1) == 0 ? 4 : 0)) & 15],
          _ => row[x],
        };
        palette.AsSpan(index * 3, 3).CopyTo(rgb.AsSpan(to));
      }
    }

    return rgb;
  }

  /// <summary>Composes a picture from its tile records: layer one copied, later layers drawn where they are not white.</summary>
  internal static byte[] Compose(IReadOnlyList<TealPaintRecord> records, TealPaintImage image) {
    var width = image.Width;
    var height = image.Height;
    var rgb = new byte[checked(width * height * 3)];
    rgb.AsSpan().Fill(255);
    var tiles = image.Columns * image.Rows;
    for (var row = 0; row < image.Rows; ++row)
    for (var column = 0; column < image.Columns; ++column)
    for (var layer = 0; layer < image.Layers; ++layer) {
      var record = records[image.FirstRecord + row * image.Columns + column + layer * tiles];
      var tile = Decode(record);
      var left = image.Tiled ? column * TealPaintImage.TileSize : 0;
      var top = image.Tiled ? row * TealPaintImage.TileSize : 0;
      for (var y = 0; y < record.Height && top + y < height; ++y)
      for (var x = 0; x < record.Width && left + x < width; ++x) {
        var from = (y * record.Width + x) * 3;
        if (layer > 0 && tile[from] >= 0xF8 && tile[from + 1] >= 0xF8 && tile[from + 2] >= 0xF8)
          continue;
        tile.AsSpan(from, 3).CopyTo(rgb.AsSpan(((top + y) * width + left + x) * 3));
      }
    }

    return rgb;
  }
}
