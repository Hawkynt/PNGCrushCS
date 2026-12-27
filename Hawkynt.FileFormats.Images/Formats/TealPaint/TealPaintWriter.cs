using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.TealPaint;

/// <summary>Writes TealPaint databases: back as they were read, or new ones laid out as PicUtil lays them out.</summary>
public static class TealPaintWriter {

  private const int _THUMB_WIDTH = 20;
  private const int _THUMB_HEIGHT = 18;
  private const int _MONO_THUMBNAIL = 16 + 4 * _THUMB_HEIGHT;
  private const int _COLOR_THUMBNAIL = _THUMB_WIDTH * _THUMB_HEIGHT;

  /// <summary>paintlib's new-database header from offset 32: attributes, version, three dates, modification number, the
  /// AppInfo and SortInfo offsets, type Data, creator TlPt and the ID seed.</summary>
  private static readonly byte[] _HeaderTail = [
    0x00, 0x08, 0x00, 0x00, 0x33, 0xB8, 0xBD, 0xA5, 0x33, 0xB8, 0xBD, 0xA5, 0x33, 0xB8, 0xBD, 0xA5,
    0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x44, 0x61, 0x74, 0x61,
    0x54, 0x6C, 0x50, 0x74, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
  ];

  /// <summary>Writes the database: its header, a rebuilt record table, the bytes after the table and every record.</summary>
  public static byte[] ToBytes(TealPaintFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Header is not { Length: 76 })
      throw new InvalidDataException("A TealPaint header holds 76 bytes before its record count.");
    if (file.Records.Count is 0 or > ushort.MaxValue)
      throw new InvalidDataException($"A TealPaint database holds 1 to 65535 records, not {file.Records.Count}.");

    var output = new MemoryStream();
    output.Write(file.Header);
    Span<byte> word = stackalloc byte[4];
    BinaryPrimitives.WriteUInt16BigEndian(word, (ushort)file.Records.Count);
    output.Write(word[..2]);
    long offset = TealPaintFile.HeaderSize + file.Records.Count * 8L + file.Gap.Length;
    foreach (var record in file.Records) {
      BinaryPrimitives.WriteUInt32BigEndian(word, checked((uint)offset));
      output.Write(word);
      output.WriteByte(record.Attributes);
      output.WriteByte((byte)(record.UniqueId >> 16));
      output.WriteByte((byte)(record.UniqueId >> 8));
      output.WriteByte((byte)record.UniqueId);
      offset += record.Data.Length;
    }

    output.Write(file.Gap);
    foreach (var record in file.Records)
      output.Write(record.Data);

    return output.ToArray();
  }

  /// <summary>A new one-picture database: the picture cut into 160 × 160 tiles at the smallest depth that holds it exactly.</summary>
  public static TealPaintFile FromRawImage(RawImage image, string title) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentNullException.ThrowIfNull(title);
    if (image.Width is < 1 or > 32767 || image.Height is < 1 or > 32767)
      throw new InvalidDataException($"TealPaint pictures are 1 to 32767 pixels a side, not {image.Width}×{image.Height}.");

    var rgb = _OnWhite(image);
    var depth = _Depth(rgb, out var indices);
    var tile = TealPaintImage.TileSize;
    var columns = (image.Width + tile - 1) / tile;
    var rows = (image.Height + tile - 1) / tile;
    var records = new List<TealPaintRecord>();
    for (var row = 0; row < rows; ++row)
    for (var column = 0; column < columns; ++column)
      records.Add(_Tile(rgb, indices, image.Width, image.Height, depth, column, row, $"#({column},{row}) - {image.Width}x{image.Height} {title}"));

    var header = new byte[76];
    var name = Encoding.Latin1.GetBytes(title);
    name.AsSpan(0, Math.Min(name.Length, 31)).CopyTo(header);
    _HeaderTail.CopyTo(header, 32);
    return TealPaintReader.FromBytes(ToBytes(new() { Header = header, Gap = [0, 0], Records = records, Images = [] }));
  }

  /// <summary>Red, green and blue per pixel, alpha composited onto white.</summary>
  private static byte[] _OnWhite(RawImage image) {
    var rgba = image.ToRgba32();
    var rgb = new byte[image.Width * image.Height * 3];
    for (int i = 0, o = 0; o < rgb.Length; i += 4, o += 3) {
      var alpha = rgba[i + 3];
      for (var c = 0; c < 3; ++c)
        rgb[o + c] = (byte)((rgba[i + c] * alpha + 255 * (255 - alpha) + 127) / 255);
    }

    return rgb;
  }

  /// <summary>The smallest depth whose colours hold every pixel, with each pixel's stored value at that depth.</summary>
  private static int _Depth(byte[] rgb, out int[] values) {
    var pixels = rgb.Length / 3;
    values = new int[pixels];
    foreach (var (depth, entries) in new[] { (1, _Mono), (2, _Of(TealPaintPalette.Remap2)), (4, _Of(TealPaintPalette.Remap4)), (8, _Of256()) }) {
      var fits = true;
      for (var p = 0; p < pixels && fits; ++p) {
        if (entries.TryGetValue(_Key(rgb, p), out var value))
          values[p] = value;
        else
          fits = false;
      }

      if (fits)
        return depth;
    }

    for (var p = 0; p < pixels; ++p)
      values[p] = ((rgb[p * 3] & 0xF8) << 8) | ((rgb[p * 3 + 1] & 0xFC) << 3) | (rgb[p * 3 + 2] >> 3);
    return 16;
  }

  private static int _Key(byte[] rgb, int pixel) => (rgb[pixel * 3] << 16) | (rgb[pixel * 3 + 1] << 8) | rgb[pixel * 3 + 2];

  private static readonly Dictionary<int, int> _Mono = new() { [0xFFFFFF] = 0, [0] = 1 };

  /// <summary>Stored value per colour of a remapped depth; the first value showing a colour wins.</summary>
  private static Dictionary<int, int> _Of(byte[] remap) {
    var map = new Dictionary<int, int>();
    for (var v = 0; v < remap.Length; ++v) {
      var at = remap[v] * 3;
      map.TryAdd((TealPaintPalette.Rgb[at] << 16) | (TealPaintPalette.Rgb[at + 1] << 8) | TealPaintPalette.Rgb[at + 2], v);
    }

    return map;
  }

  private static Dictionary<int, int> _Of256() {
    var identity = new byte[256];
    for (var i = 0; i < 256; ++i)
      identity[i] = (byte)i;
    return _Of(identity);
  }

  private static TealPaintRecord _Tile(byte[] rgb, int[] values, int width, int height, int depth, int column, int row, string name) {
    var tile = TealPaintImage.TileSize;
    var stride = TealPaintCodec.RowBytes(tile, depth);
    var body = new byte[stride * tile];
    if (depth == 16)
      body.AsSpan().Fill(0xFF);

    for (var y = 0; y < tile && row * tile + y < height; ++y)
    for (var x = 0; x < tile && column * tile + x < width; ++x) {
      var value = values[(row * tile + y) * width + column * tile + x];
      var line = y * stride;
      switch (depth) {
        case 1: body[line + (x >> 3)] |= (byte)(value << (7 - (x & 7))); break;
        case 2: body[line + (x >> 2)] |= (byte)(value << (6 - ((x & 3) << 1))); break;
        case 4: body[line + (x >> 1)] |= (byte)(value << ((x & 1) == 0 ? 4 : 0)); break;
        case 8: body[line + x] = (byte)value; break;
        default:
          body[line + x * 2] = (byte)(value >> 8);
          body[line + x * 2 + 1] = (byte)value;
          break;
      }
    }

    var packed = TealPaintCodec.Compress(body);
    var compressed = packed.Length < body.Length;
    if (compressed)
      body = packed;

    var thumbnails = _MONO_THUMBNAIL + (depth >= 8 ? _COLOR_THUMBNAIL : 0);
    var nameBytes = Encoding.Latin1.GetBytes(name);
    var data = new byte[TealPaintRecord.HeaderSize + thumbnails + body.Length + nameBytes.Length + 1];
    var span = data.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, TealPaintRecord.HeaderSize);
    BinaryPrimitives.WriteUInt32BigEndian(span[4..], _MONO_THUMBNAIL);
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], (uint)(TealPaintRecord.HeaderSize + thumbnails));
    BinaryPrimitives.WriteUInt32BigEndian(span[12..], (uint)body.Length);
    BinaryPrimitives.WriteUInt32BigEndian(span[16..], (uint)(TealPaintRecord.HeaderSize + thumbnails + body.Length));
    data[20] = depth >= 8 ? TealPaintRecord.ColorThumbnailFlag : (byte)0;
    data[21] = compressed ? (byte)1 : (byte)0;
    BinaryPrimitives.WriteUInt16BigEndian(span[22..], (ushort)tile);
    BinaryPrimitives.WriteUInt16BigEndian(span[24..], (ushort)tile);
    BinaryPrimitives.WriteUInt16BigEndian(span[26..], (ushort)depth);
    _Thumbnails(rgb, width, height, column, row, span.Slice(TealPaintRecord.HeaderSize, thumbnails), depth >= 8);
    body.CopyTo(span[(TealPaintRecord.HeaderSize + thumbnails)..]);
    nameBytes.CopyTo(span[(TealPaintRecord.HeaderSize + thumbnails + body.Length)..]);
    return new(0, 0, data);
  }

  /// <summary>Nearest-neighbour 20 × 18 thumbnails of one tile: monochrome, and in colour when asked.</summary>
  private static void _Thumbnails(byte[] rgb, int width, int height, int column, int row, Span<byte> target, bool color) {
    var tile = TealPaintImage.TileSize;
    BinaryPrimitives.WriteUInt16BigEndian(target, _THUMB_WIDTH);
    BinaryPrimitives.WriteUInt16BigEndian(target[2..], _THUMB_HEIGHT);
    BinaryPrimitives.WriteUInt16BigEndian(target[4..], 4);
    for (var ty = 0; ty < _THUMB_HEIGHT; ++ty)
    for (var tx = 0; tx < _THUMB_WIDTH; ++tx) {
      var x = column * tile + tx * tile / _THUMB_WIDTH;
      var y = row * tile + ty * tile / _THUMB_HEIGHT;
      int r = 255, g = 255, b = 255;
      if (x < width && y < height) {
        var at = (y * width + x) * 3;
        (r, g, b) = (rgb[at], rgb[at + 1], rgb[at + 2]);
      }

      if (g < 127)
        target[16 + ty * 4 + (tx >> 3)] |= (byte)(0x80 >> (tx & 7));
      if (color)
        target[_MONO_THUMBNAIL + ty * _THUMB_WIDTH + tx] = _Nearest(r, g, b);
    }
  }

  private static byte _Nearest(int r, int g, int b) {
    var best = 0;
    var distance = int.MaxValue;
    for (var i = 0; i < 256; ++i) {
      var dr = TealPaintPalette.Rgb[i * 3] - r;
      var dg = TealPaintPalette.Rgb[i * 3 + 1] - g;
      var db = TealPaintPalette.Rgb[i * 3 + 2] - b;
      var d = dr * dr + dg * dg + db * db;
      if (d < distance)
        (best, distance) = (i, d);
    }

    return (byte)best;
  }
}
