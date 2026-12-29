using System;
using System.IO;

namespace FileFormat.Pict;

/// <summary>The unpacked pixels of one raster in a picture.</summary>
/// <param name="Bounds">The rectangle it covers in its own coordinates.</param>
/// <param name="Indices">A number in <paramref name="Colors"/> for every pixel, or null where the pixels are colours.</param>
/// <param name="Colors">Triplets of red, green and blue: 256 for the numbers, or one for every pixel.</param>
internal sealed record PictRaster(QuickDrawRect Bounds, byte[]? Indices, byte[] Colors) {

  /// <summary>Rows shorter than this are stored as they are.</summary>
  internal const int ShortestPackedRow = 8;

  /// <summary>Rows longer than this have a packed length of two bytes.</summary>
  internal const int LongestByteCountedRow = 250;

  private const int _NOT_PACKED = 1, _WITHOUT_PAD = 2, _PACKED_WORDS = 3, _PACKED_COMPONENTS = 4;

  public int Color(int x, int y) {
    var at = 3 * (y * this.Bounds.Width + x);
    if (this.Indices != null)
      at = 3 * this.Indices[at / 3];

    return this.Colors[at] << 16 | this.Colors[at + 1] << 8 | this.Colors[at + 2];
  }

  /// <summary>Reads the rows of a bitmap or of a pixmap with a colour table.</summary>
  public static PictRaster ReadIndexed(ref QuickDrawReader reader, QuickDrawPixMap map, byte[] colors) {
    if (map.ValidateIndexed() is { } error)
      throw new InvalidDataException(error);

    var isPacked = map.PackType != _NOT_PACKED && map.RowBytes >= ShortestPackedRow;
    var (width, height) = _Extent(reader, map, isPacked);
    var result = new byte[width * height];
    var row = new byte[map.RowBytes];
    for (var y = 0; y < height; ++y) {
      _ReadRow(ref reader, map.RowBytes, isPacked, 1, row);
      QuickDrawPixMap.UnpackRow(row, map.PixelSize, result.AsSpan(y * width, width));
    }

    return new(map.Bounds, result, colors);
  }

  /// <summary>Reads the rows of a pixmap whose pixels are colours.</summary>
  public static PictRaster ReadDirect(ref QuickDrawReader reader, QuickDrawPixMap map) {
    var isPacked = map.RowBytes >= ShortestPackedRow && map.PackType is not (_NOT_PACKED or _WITHOUT_PAD);
    var (width, height) = _Extent(reader, map, isPacked);
    return map.PixelSize switch {
      16 when map.PackType is 0 or _NOT_PACKED or _PACKED_WORDS => _ReadWords(ref reader, map, isPacked, width, height),
      32 when map.PackType is 0 or _NOT_PACKED or _WITHOUT_PAD or _PACKED_COMPONENTS => _ReadLongs(ref reader, map, isPacked, width, height),
      _ => throw new InvalidDataException($"A PICT raster of {map.PixelSize} bits a pixel and packing {map.PackType} is not one this reads."),
    };
  }

  private static PictRaster _ReadWords(ref QuickDrawReader reader, QuickDrawPixMap map, bool isPacked, int width, int height) {
    if (2L * width > map.RowBytes)
      throw new InvalidDataException($"{width} pixels of 16 bits do not fit into {map.RowBytes} bytes.");

    var result = new byte[3 * width * height];
    var row = new byte[map.RowBytes];
    for (int y = 0, to = 0; y < height; ++y) {
      _ReadRow(ref reader, map.RowBytes, isPacked, 2, row);
      for (var x = 0; x < width; ++x, to += 3) {
        var value = row[2 * x] << 8 | row[2 * x + 1];
        (result[to], result[to + 1], result[to + 2]) = (_Expand(value >> 10), _Expand(value >> 5), _Expand(value));
      }
    }

    return new(map.Bounds, null, result);
  }

  private static PictRaster _ReadLongs(ref QuickDrawReader reader, QuickDrawPixMap map, bool isPacked, int width, int height) {
    var result = new byte[3 * width * height];
    if (isPacked) {
      if (map.ComponentCount is not (3 or 4))
        throw new InvalidDataException($"A PICT raster of {map.ComponentCount} components is not one this reads.");

      // Every red of the row, then every green, then every blue; where there are four, something unused comes first.
      var row = new byte[map.ComponentCount * width];
      var red = (map.ComponentCount - 3) * width;
      for (int y = 0, to = 0; y < height; ++y) {
        _ReadRow(ref reader, map.RowBytes, true, 1, row);
        for (var x = 0; x < width; ++x, to += 3)
          (result[to], result[to + 1], result[to + 2]) = (row[red + x], row[red + width + x], row[red + 2 * width + x]);
      }

      return new(map.Bounds, null, result);
    }

    // Four bytes a pixel with the first unused, or three where that one was dropped.
    var size = map.PackType == _WITHOUT_PAD || 4L * width > map.RowBytes ? 3 : 4;
    var stride = map.PackType == _WITHOUT_PAD ? 3 * width : map.RowBytes;
    if ((long)size * width > stride)
      throw new InvalidDataException($"{width} pixels of 32 bits do not fit into {map.RowBytes} bytes.");

    for (int y = 0, to = 0; y < height; ++y) {
      var row = reader.Take(stride);
      for (var x = 0; x < width; ++x, to += 3)
        row.Slice(size * x + size - 3, 3).CopyTo(result.AsSpan(to));
    }

    return new(map.Bounds, null, result);
  }

  /// <summary>Refuses a raster that claims more than the bytes that are left can unpack to.</summary>
  private static (int Width, int Height) _Extent(QuickDrawReader reader, QuickDrawPixMap map, bool isPacked) {
    var (width, height) = (map.Bounds.Width, map.Bounds.Height);
    if (map.Bounds.IsEmpty || map.RowBytes == 0)
      throw new InvalidDataException($"A PICT raster of {width}x{height} has no pixels.");

    // Two bytes become 128 at most, or 256 where words are packed.
    if ((long)map.RowBytes * height > reader.Remaining * (isPacked ? 128L : 4 / 3d) + map.RowBytes || 3L * width * height > int.MaxValue / 2)
      throw new InvalidDataException($"A PICT raster of {width}x{height} does not fit into {reader.Remaining} bytes.");

    return (width, height);
  }

  private static void _ReadRow(ref QuickDrawReader reader, int rowBytes, bool isPacked, int unit, byte[] row) {
    if (!isPacked) {
      reader.Take(rowBytes).CopyTo(row);
      return;
    }

    var packed = reader.Take(rowBytes > LongestByteCountedRow ? reader.U16() : reader.U8());
    var to = 0;
    for (var from = 0; from < packed.Length && to < row.Length;) {
      int control = packed[from++];
      if (control == 128)
        continue;

      var count = unit * (control < 128 ? control + 1 : 257 - control);
      var stored = control < 128 ? count : unit;
      if (stored > packed.Length - from)
        throw new InvalidDataException("A packed row of a PICT ends in the middle of a run.");

      for (var i = 0; i < count && to < row.Length; ++i)
        row[to++] = packed[from + i % stored];

      from += stored;
    }

    row.AsSpan(to).Clear();
  }

  private static byte _Expand(int value) => (byte)((value & 31) << 3 | (value & 31) >> 2);
}
