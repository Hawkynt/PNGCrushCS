using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Sai2;

/// <summary>The finished picture in a document (<c>intg</c>): tiles of 256 by 256 pixels, 8 bits a channel, each row packed on its own.</summary>
internal static class Sai2Integrated {

  public const int Edge = 256;

  private const int _Full = 255;

  /// <summary>A byte cannot stand for more pixels than this: the longest run takes two, in each of three channels.</summary>
  private const int _PixelsPerByte = 23;

  private const byte _Mark = 0xFF;

  /// <summary>Unpacks the picture as red, green, blue and opacity.</summary>
  /// <param name="data">The chunk.</param>
  /// <param name="width">The width of the picture.</param>
  /// <param name="height">The height of the picture.</param>
  /// <param name="channels">4, or 3 for an opaque picture.</param>
  public static byte[] Unpack(ReadOnlyMemory<byte> data, int width, int height, int channels) {
    var (columns, rows) = (_TilesFor(width), _TilesFor(height));
    if ((long)width * height / _PixelsPerByte > data.Length)
      throw _Damaged();

    var offsets = _Offsets(data.Span, columns, rows);
    var result = new byte[width * height * 4];
    Sai2Parallel.For(offsets.Length, i => {
      var (left, top) = (i % columns * Edge, i / columns * Edge);
      _UnpackTile(data.Span[offsets[i]..], result.AsSpan((top * width + left) * 4), width * 4, Math.Min(Edge, width - left), Math.Min(Edge, height - top), channels);
    });
    return result;
  }

  /// <summary>Packs a picture of red, green, blue and opacity.</summary>
  public static byte[] Pack(byte[] pixels, int width, int height, int channels) {
    var (columns, rows) = (_TilesFor(width), _TilesFor(height));
    var tiles = new byte[columns * rows][];
    Sai2Parallel.For(tiles.Length, i => {
      var (left, top) = (i % columns * Edge, i / columns * Edge);
      tiles[i] = _PackTile(pixels.AsSpan((top * width + left) * 4), width * 4, Math.Min(Edge, width - left), Math.Min(Edge, height - top), channels);
    });

    using var target = new MemoryStream();
    using var writer = new BinaryWriter(target);
    writer.Write(Sai2Container.PackedTag);
    foreach (var tile in tiles)
      writer.Write(tile.Length + 2);
    for (var i = 0; i < tiles.Length; ++i) {
      var column = i % columns;
      writer.Write([_Mark, (byte)column]);
      writer.Write(tiles[i]);
      if (column == columns - 1)
        writer.Write([_Mark, (byte)columns]);
    }

    Sai2Container.Align(target);
    return target.ToArray();
  }

  private static int _TilesFor(int edge) => (edge + Edge - 1) / Edge;

  /// <summary>Where each tile begins, behind its mark. The end of a row of tiles has a mark as well.</summary>
  private static int[] _Offsets(ReadOnlySpan<byte> data, int columns, int rows) {
    var result = new int[columns * rows];
    var at = 4L + 4L * result.Length;
    if (data.Length < at || !data.StartsWith(Sai2Container.PackedTag))
      throw _Damaged();

    for (var i = 0; i < result.Length; ++i) {
      var column = i % columns;
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(4 + 4 * i)..]);
      if (size < 2 || !_IsMarked(data, at, column))
        throw _Damaged();

      result[i] = (int)at + 2;
      at += size;
      if (column < columns - 1)
        continue;

      if (!_IsMarked(data, at, columns))
        throw _Damaged();
      at += 2;
    }

    return result;
  }

  private static bool _IsMarked(ReadOnlySpan<byte> data, long at, int number) => at + 2 <= data.Length && data[(int)at] == _Mark && data[(int)at + 1] == (byte)number;

  private static void _UnpackTile(ReadOnlySpan<byte> data, Span<byte> target, int stride, int width, int height, int channels) {
    Span<short> differences = stackalloc short[width];
    Span<ushort> values = stackalloc ushort[width * 4 * 2];
    values.Clear();
    for (var y = 0; y < height; ++y) {
      var above = values[((y + 1) % 2 * width * 4)..];
      var row = values[(y % 2 * width * 4)..];
      var reader = new Sai2BitReader(data);
      for (var channel = 0; channel < channels; ++channel) {
        reader.Read(differences);
        if (!Sai2Prediction.Restore(differences, above.Slice(channel * width, width), row.Slice(channel * width, width), _Full))
          throw _Damaged();
      }

      data = data[reader.BytesRead..];
      for (var x = 0; x < width; ++x) {
        var pixel = target.Slice(y * stride + x * 4, 4);
        (pixel[0], pixel[1], pixel[2], pixel[3]) = ((byte)row[2 * width + x], (byte)row[width + x], (byte)row[x], channels < 4 ? (byte)_Full : (byte)row[3 * width + x]);
      }
    }
  }

  private static byte[] _PackTile(ReadOnlySpan<byte> pixels, int stride, int width, int height, int channels) {
    using var target = new MemoryStream();
    var writer = new Sai2BitWriter();
    Span<short> differences = stackalloc short[width];
    Span<ushort> values = stackalloc ushort[width * 4 * 2];
    values.Clear();
    for (var y = 0; y < height; ++y) {
      var above = values[((y + 1) % 2 * width * 4)..];
      var row = values[(y % 2 * width * 4)..];
      for (var channel = 0; channel < channels; ++channel) {
        var from = channel < 3 ? 2 - channel : channel;
        for (var x = 0; x < width; ++x)
          row[channel * width + x] = pixels[y * stride + x * 4 + from];
        Sai2Prediction.Take(row.Slice(channel * width, width), above.Slice(channel * width, width), differences, _Full);
        writer.Write(differences);
      }

      target.Write(writer.Finish());
    }

    return target.ToArray();
  }

  private static InvalidDataException _Damaged() => new("The finished picture of the document is damaged.");
}
