using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;
using FileFormat.Tiff;
using FileFormat.WebP;

namespace FileFormat.TileSet;

/// <summary>Puts tiles together to pictures, and cuts pictures into tiles.</summary>
internal static class TilePicture {

  /// <summary>The name of a tile's format, or <c>null</c> where it is none that is read.</summary>
  public static string? NameOf(ReadOnlySpan<byte> tile)
    => tile.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "PNG"
      : tile.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "JPEG"
      : tile.StartsWith("RIFF"u8) && tile.Length > 12 && tile[8..].StartsWith("WEBP"u8) ? "WebP"
      : tile.StartsWith("II*\0"u8) || tile.StartsWith("MM\0*"u8) ? "TIFF"
      : null;

  /// <summary>The size a tile states, or <c>null</c>.</summary>
  public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> tile) => NameOf(tile) switch {
    "PNG" when tile.Length >= 24 => _Size(BinaryPrimitives.ReadUInt32BigEndian(tile[16..]), BinaryPrimitives.ReadUInt32BigEndian(tile[20..])),
    "JPEG" => _JpegSize(tile),
    "WebP" => _WebPSize(tile),
    "TIFF" => _TiffSize(tile),
    _ => null
  };

  private static (int, int)? _Size(uint width, uint height) => width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? ((int)width, (int)height) : null;

  private static (int, int)? _JpegSize(ReadOnlySpan<byte> tile) {
    for (var at = 2; at + 9 <= tile.Length && tile[at] == 0xFF;) {
      var marker = tile[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }

      // The frame header has a number of its own for each way to code; three numbers among them are other segments.
      if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
        return _Size(BinaryPrimitives.ReadUInt16BigEndian(tile[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(tile[(at + 5)..]));

      at += 2 + BinaryPrimitives.ReadUInt16BigEndian(tile[(at + 2)..]);
    }

    return null;
  }

  private static (int, int)? _WebPSize(ReadOnlySpan<byte> tile) {
    if (tile.Length < 30)
      return null;

    var chunk = tile[20..];
    if (tile[12..].StartsWith("VP8 "u8))
      return _Size(BinaryPrimitives.ReadUInt16LittleEndian(chunk[6..]) & 0x3FFFu, BinaryPrimitives.ReadUInt16LittleEndian(chunk[8..]) & 0x3FFFu);
    if (tile[12..].StartsWith("VP8L"u8))
      return BinaryPrimitives.ReadUInt32LittleEndian(chunk[1..]) is var bits ? _Size((bits & 0x3FFF) + 1, (bits >> 14 & 0x3FFF) + 1) : null;
    return tile[12..].StartsWith("VP8X"u8)
      ? _Size((BinaryPrimitives.ReadUInt32LittleEndian(chunk[3..]) >> 8) + 1, (BinaryPrimitives.ReadUInt32LittleEndian(chunk[6..]) >> 8) + 1)
      : null;
  }

  private static (int, int)? _TiffSize(ReadOnlySpan<byte> tile) {
    const int WIDTH = 256, HEIGHT = 257, SHORT = 3;
    var isLittle = tile[0] == 'I';
    uint Long(ReadOnlySpan<byte> data) => isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
    uint Short(ReadOnlySpan<byte> data) => isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    if (tile.Length < 8 || Long(tile[4..]) is var start && start > tile.Length - 2)
      return null;

    var entries = tile[(int)start..];
    var (width, height) = (0u, 0u);
    for (int i = 0, count = (int)Short(entries); i < count && 14 + i * 12 <= entries.Length; ++i) {
      var entry = entries.Slice(2 + i * 12, 12);
      var value = Short(entry[2..]) == SHORT ? Short(entry[8..]) : Long(entry[8..]);
      switch (Short(entry)) {
        case WIDTH:
          width = value;
          break;
        case HEIGHT:
          height = value;
          break;
      }
    }

    return _Size(width, height);
  }

  private static RawImage _Decode(byte[] tile) => NameOf(tile) switch {
    "PNG" => PngFile.ToRawImage(PngReader.FromBytes(tile)),
    "JPEG" => JpegFile.ToRawImage(JpegReader.FromBytes(tile)),
    "WebP" => WebPFile.ToRawImage(WebPReader.FromBytes(tile)),
    "TIFF" => TiffFile.ToRawImage(TiffReader.FromBytes(tile)),
    _ => throw new InvalidDataException("it is no picture of a known format")
  };

  /// <summary>Draws a part of a level in RGBA; places without a tile are transparent.</summary>
  public static byte[] Draw(TileLevel level, long left, long top, int width, int height) {
    var tiles = _Within(level, left, top, width, height);
    var result = new byte[checked(width * height * 4)];
    _ForEachTile(level, tiles, static image => image.ToRgba32(), (tile, pixels) =>
      _ForEachRow(level, tile, left, top, width, height, (from, to, count) => pixels.AsSpan(from * 4, count * 4).CopyTo(result.AsSpan(to * 4))));
    return result;
  }

  /// <summary>The samples of a part of a coverage, and not-a-number for places without data. They are the stored ones, or the values.</summary>
  public static double[] Measure(TileLevel level, long left, long top, int width, int height, bool stored = false) {
    var coverage = level.Coverage!;
    var tiles = _Within(level, left, top, width, height);
    var result = new double[checked(width * height)];
    result.AsSpan().Fill(double.NaN);
    _ForEachTile(level, tiles, image => _Samples(image, coverage), (tile, samples) =>
      _ForEachRow(level, tile, left, top, width, height, (from, to, count) => {
        for (var i = 0; i < count; ++i)
          result[to + i] = coverage.IsFloat || stored ? samples[from + i] : (samples[from + i] * tile.Scale + tile.Offset) * coverage.Scale + coverage.Offset;
      }));
    return result;
  }

  private static double[] _Samples(RawImage image, TileCoverage coverage) {
    var result = new double[image.Width * image.Height];
    var data = image.PixelData.AsSpan();
    switch (image.Format) {
      case PixelFormat.GrayF32 when coverage.IsFloat:
        for (var i = 0; i < result.Length; ++i)
          result[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]);
        break;
      case PixelFormat.Gray16 when !coverage.IsFloat:
        for (var i = 0; i < result.Length; ++i)
          result[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]);
        break;
      case PixelFormat.Gray8 when !coverage.IsFloat:
        for (var i = 0; i < result.Length; ++i)
          result[i] = data[i];
        break;
      default:
        throw new InvalidDataException($"its pixels are {image.Format}, which is no measurement of its coverage");
    }

    if (coverage.NullSample is { } gap) {
      // The sample is stated with more digits than a tile keeps.
      var near = coverage.IsFloat ? (float)gap : gap;
      for (var i = 0; i < result.Length; ++i)
        if (result[i] == near)
          result[i] = double.NaN;
    }

    return result;
  }

  private static List<Tile> _Within(TileLevel level, long left, long top, int width, int height) {
    var tiles = level.Tiles.Where(t
      => t.Column * level.TileWidth < left + width && (t.Column + 1) * level.TileWidth > left
      && t.Row * level.TileHeight < top + height && (t.Row + 1) * level.TileHeight > top).ToList();

    // Sizes first, so that nothing is unpacked for a picture that will not come about.
    foreach (var data in tiles.Select(static t => t.Data).Distinct(ReferenceEqualityComparer.Instance).Cast<byte[]>())
      if (SizeOf(data) is var size && size != (level.TileWidth, level.TileHeight))
        throw new InvalidDataException(size is { } other
          ? $"Level {level.Zoom} has tiles of {level.TileWidth} by {level.TileHeight} pixels and one of {other.Width} by {other.Height}."
          : $"Level {level.Zoom} has a tile that is no picture of a known format.");

    return tiles;
  }

  /// <summary>Unpacks every tile once, also where it is used at many places, as those of the open sea are.</summary>
  private static void _ForEachTile<T>(TileLevel level, List<Tile> tiles, Func<RawImage, T> convert, Action<Tile, T> draw) {
    try {
      Parallel.ForEach(tiles.GroupBy(static t => t.Data, ReferenceEqualityComparer.Instance), group => {
        T pixels;
        try {
          pixels = convert(_Decode((byte[])group.Key!));
        } catch (Exception e) when (e is not OutOfMemoryException) {
          throw new InvalidDataException($"Tile {group.First().Column}, {group.First().Row} of level {level.Zoom} cannot be read: {e.Message}", e);
        }

        foreach (var tile in group)
          draw(tile, pixels);
      });
    } catch (AggregateException e) {
      throw e.InnerExceptions.OfType<OutOfMemoryException>().FirstOrDefault() ?? (Exception)new InvalidDataException(e.InnerExceptions[0].Message, e.InnerExceptions[0]);
    }
  }

  private static void _ForEachRow(TileLevel level, Tile tile, long left, long top, int width, int height, Action<int, int, int> copy) {
    var (x, y) = (tile.Column * level.TileWidth - left, tile.Row * level.TileHeight - top);
    var (from, to) = ((int)Math.Max(0, -x), (int)Math.Min(level.TileWidth, width - x));
    for (var row = (int)Math.Max(0, -y); row < level.TileHeight && y + row < height; ++row)
      copy(row * level.TileWidth + from, (int)((y + row) * width + x + from), to - from);
  }

  /// <summary>Cuts a picture into tiles, which begin at a pixel of the grid that need not be the corner of one.</summary>
  public static IEnumerable<Tile> Cut(RawImage image, long left, long top, int size, TileFormat format) {
    var pixels = image.ToRgba32();
    var tile = new byte[size * size * 4];
    foreach (var (column, row, place) in _Places(image.Width, image.Height, left, top, size)) {
      var isWhole = place is { Left: 0, Top: 0 } && place.Width == size && place.Height == size;
      if (!isWhole)
        tile.AsSpan().Clear();
      for (var y = 0; y < place.Height; ++y)
        pixels.AsSpan((int)(((place.Y + y) * (long)image.Width + place.X) * 4), place.Width * 4).CopyTo(tile.AsSpan(((place.Top + y) * size + place.Left) * 4));
      yield return new(column, row, _Encode(tile, size, format));
    }
  }

  /// <summary>Cuts samples into tiles; what is left over of the last ones is filled.</summary>
  public static IEnumerable<Tile> CutSamples<T>(ReadOnlyMemory<T> samples, int width, int height, int size, T filling, Func<T[], byte[]> encode) where T : unmanaged {
    foreach (var (column, row, place) in _Places(width, height, 0, 0, size)) {
      var tile = new T[size * size];
      tile.AsSpan().Fill(filling);
      for (var y = 0; y < place.Height; ++y)
        samples.Span.Slice((place.Y + y) * width + place.X, place.Width).CopyTo(tile.AsSpan(y * size));
      yield return new(column, row, encode(tile));
    }
  }

  private readonly record struct _Place(int X, int Y, int Left, int Top, int Width, int Height);

  private static IEnumerable<(long Column, long Row, _Place Place)> _Places(int width, int height, long left, long top, int size) {
    for (var column = left / size; column * size < left + width; ++column)
      for (var row = top / size; row * size < top + height; ++row) {
        var (x, y) = ((int)Math.Max(0, column * size - left), (int)Math.Max(0, row * size - top));
        var (insideX, insideY) = ((int)(left + x - column * size), (int)(top + y - row * size));
        yield return (column, row, new(x, y, insideX, insideY, Math.Min(size - insideX, width - x), Math.Min(size - insideY, height - y)));
      }
  }

  private static byte[] _Encode(byte[] pixels, int size, TileFormat format) {
    var isOpaque = true;
    for (var i = 3; i < pixels.Length && isOpaque; i += 4)
      isOpaque = pixels[i] == 255;

    var image = new RawImage { Width = size, Height = size, Format = PixelFormat.Rgba32, PixelData = pixels };
    if (isOpaque)
      image = image.EnsureFormat(PixelFormat.Rgb24);

    return format switch {
      TileFormat.Jpeg when isOpaque => JpegWriter.ToBytes(JpegFile.FromRawImage(image)),
      TileFormat.WebP => WebPWriter.ToBytes(WebPFile.FromRawImage(image)),
      _ => PngWriter.ToBytes(PngFile.FromRawImage(isOpaque ? image : new() { Width = size, Height = size, Format = PixelFormat.Rgba32, PixelData = pixels[..] }))
    };
  }

  /// <summary>A tile of 16-bit grey, as coverages of whole numbers have.</summary>
  public static byte[] EncodeGray16(ushort[] samples, int size) {
    var data = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), samples[i]);
    return PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = size, Height = size, Format = PixelFormat.Gray16, PixelData = data }));
  }

  /// <summary>A tile of 32-bit floating-point numbers, as the other coverages have.</summary>
  public static byte[] EncodeFloat(float[] samples, int size) {
    const int FLOATING_POINT = 3;
    var data = new byte[samples.Length * 4];
    for (var i = 0; i < samples.Length; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), samples[i]);
    return TiffWriter.ToBytes(
      new() { Width = size, Height = size, SamplesPerPixel = 1, BitsPerSample = 32, SampleFormat = FLOATING_POINT, ColorMode = TiffColorMode.Grayscale, PixelData = data },
      TiffCompression.Lzw, stripRowCount: size);
  }
}
