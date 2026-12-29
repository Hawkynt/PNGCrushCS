using System;
using System.IO;

namespace FileFormat.Pict;

/// <summary>The head of QuickDraw's bitmaps (one bit a pixel) and pixmaps, without the address it opens with.</summary>
internal readonly record struct QuickDrawPixMap(bool HasColors, int RowBytes, QuickDrawRect Bounds, int PackType, int PixelSize, int ComponentCount, long TableOffset) {

  /// <summary>Bytes of a colour table before its entries, and bytes of an entry.</summary>
  internal const int TableHeadSize = 8, TableEntrySize = 8;

  private const int _COLORS = 256;
  private const int _FLAG_IN_ORDER = 0x8000;

  /// <summary>Reads the 10 bytes of a bitmap, or the 46 of a pixmap where the highest bit says it is one.</summary>
  public static QuickDrawPixMap ReadFrom(ref QuickDrawReader reader) {
    var stride = reader.U16();
    var bounds = reader.Rect();
    if ((stride & 0x8000) == 0)
      return new(false, stride & 0x3FFF, bounds, 0, 1, 1, 0);

    reader.Skip(2); // version
    var packType = reader.U16();
    reader.Skip(4 + 4 + 4 + 2); // packed size, resolutions, pixel type
    var pixelSize = reader.U16();
    var components = reader.U16();
    reader.Skip(2 + 4); // component size, plane bytes
    var table = reader.U32();
    reader.Skip(4);
    return new(true, stride & 0x3FFF, bounds, packType, pixelSize, components, table);
  }

  /// <summary>Reads a colour table into 256 triplets; colours the table does not name are black.</summary>
  /// <remarks>
  /// An entry names the pixel value it is for, unless a flag says they are in order. Some programs left the values at
  /// zero, or put something else there.
  /// </remarks>
  public static byte[] ReadColorTable(ref QuickDrawReader reader) {
    reader.Skip(4);
    var inOrder = (reader.U16() & _FLAG_IN_ORDER) != 0;
    var count = reader.U16() + 1;
    var entries = new QuickDrawReader(reader.Take(count * TableEntrySize));
    var result = new byte[3 * _COLORS];
    var hasZero = false;
    for (var i = 0; i < count; ++i) {
      // Some programs number none of the colours; then only the first is 0 by right.
      var value = entries.U16();
      if (inOrder || value == 0 && hasZero || value >= _COLORS)
        value = i;

      hasZero |= value == 0;

      var (red, green, blue) = (entries.U16(), entries.U16(), entries.U16());
      if (value < _COLORS)
        (result[3 * value], result[3 * value + 1], result[3 * value + 2]) = ((byte)(red >> 8), (byte)(green >> 8), (byte)(blue >> 8));
    }

    return result;
  }

  /// <summary>Says why there are no pixels of 1, 2, 4 or 8 bits in this, or null.</summary>
  public string? ValidateIndexed() => this switch {
    { Bounds.IsEmpty: true } => $"A QuickDraw pixmap of {this.Bounds.Width}x{this.Bounds.Height} has no pixels.",
    { PixelSize: not (1 or 2 or 4 or 8) } => $"QuickDraw has no colour table for pixels of {this.PixelSize} bits.",
    _ when (long)this.Bounds.Width * this.PixelSize > this.RowBytes * 8L => $"{this.Bounds.Width} pixels of {this.PixelSize} bits do not fit into {this.RowBytes} bytes.",
    _ => null,
  };

  /// <summary>Takes the pixels of one row apart.</summary>
  public static void UnpackRow(ReadOnlySpan<byte> row, int pixelSize, Span<byte> pixels) {
    var mask = (1 << pixelSize) - 1;
    for (var x = 0; x < pixels.Length; ++x) {
      var bit = x * pixelSize;
      pixels[x] = (byte)(row[bit >> 3] >> (8 - pixelSize - (bit & 7)) & mask);
    }
  }

  /// <summary>Reads rows that are not packed and takes their pixels apart.</summary>
  public byte[] ReadIndexed(ref QuickDrawReader reader) {
    if (this.ValidateIndexed() is { } error)
      throw new InvalidDataException(error);

    var (width, height) = (this.Bounds.Width, this.Bounds.Height);
    var rows = reader.Take((int)Math.Min((long)this.RowBytes * height, int.MaxValue));
    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
      UnpackRow(rows.Slice(y * this.RowBytes, this.RowBytes), this.PixelSize, result.AsSpan(y * width, width));

    return result;
  }
}
