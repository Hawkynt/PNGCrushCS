using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Wmf;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Emf;

/// <summary>Decodes the pictures inside metafile records.</summary>
internal static class EmfBitmaps {

  /// <summary>The most pixels one embedded picture may have.</summary>
  private const long _MaximumPixels = 128L * 1024 * 1024;

  /// <summary>Decodes a device independent bitmap whose header and pixels lie apart.</summary>
  /// <param name="header">The information header with its colour masks and palette.</param>
  /// <param name="bits">The pixels.</param>
  /// <param name="palette">The colours the palette entries stand for when they are indices, red first.</param>
  /// <param name="premultiplied">Whether the fourth byte of a 32-bit pixel is an alpha its colours are multiplied by; otherwise it means nothing.</param>
  public static RawImage Decode(ReadOnlySpan<byte> header, ReadOnlySpan<byte> bits, Rgba32[]? palette = null, bool premultiplied = false) {
    var info = new EmfCursor(header);
    var size = info.I32();
    int width, height, depth, compression = 0, used = 0;
    if (size == 12) {
      (width, height) = (info.U16(), info.U16());
      info.Skip(2);
      depth = info.U16();
    } else {
      if (size < 40)
        throw new InvalidDataException($"A picture in the metafile has a header of {size} bytes.");

      (width, height) = (info.I32(), info.I32());
      info.Skip(2);
      (depth, compression) = (info.U16(), info.I32());
      info.Skip(12);
      used = info.I32();
    }

    if (compression is 4 or 5)
      return Compressed(bits);

    if (width <= 0 || height is 0 or int.MinValue || (long)width * Math.Abs(height) > _MaximumPixels)
      throw new InvalidDataException($"A picture in the metafile states a size of {width}x{height}.");

    if (depth == 32 && compression == 0)
      return _Decode32(bits, width, height, premultiplied);

    if ((compression, depth) is not ((0, 1 or 4 or 8 or 16 or 24) or (1, 8) or (2, 4) or (3, 16 or 32)))
      throw new InvalidDataException($"A picture in the metafile has {depth} bits a pixel in compression {compression}, which does not exist.");

    if (compression is 0 or 3 && ((long)width * depth + 31) / 32 * 4 * Math.Abs(height) > bits.Length)
      throw new InvalidDataException($"A picture of {width}x{height} at {depth} bits needs more than the {bits.Length} bytes the metafile holds for it.");

    var entries = depth <= 8 ? used > 0 && used < 1 << depth ? used : 1 << depth : 0;
    var masks = compression == 3 && size == 40 ? 12 : 0;
    if (size < 0 || size > header.Length - masks)
      throw new InvalidDataException("A picture in the metafile has a header longer than its record.");

    var colours = _Palette(header[(size + masks)..], entries, size == 12 ? 3 : 4, palette);
    var file = new byte[14 + size + masks + colours.Length + bits.Length];
    file[0] = (byte)'B';
    file[1] = (byte)'M';
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), file.Length - bits.Length);
    header[..(size + masks)].CopyTo(file.AsSpan(14));
    if (size >= 40 && entries > 0)
      BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14 + 32), entries);

    colours.CopyTo(file, 14 + size + masks);
    bits.CopyTo(file.AsSpan(file.Length - bits.Length));

    var image = _ToRgba(BmpFile.ToRawImage(BmpReader.FromSpan(file)));
    for (var i = 3; i < image.PixelData.Length; i += 4)
      image.PixelData[i] = 255;
    return image;
  }

  private static byte[] _Palette(ReadOnlySpan<byte> stored, int entries, int entrySize, Rgba32[]? palette) {
    var colours = new byte[entries * entrySize];
    if (palette == null) {
      stored[..Math.Min(stored.Length, colours.Length)].CopyTo(colours);
      return colours;
    }

    for (var i = 0; i < entries && i * 2 + 2 <= stored.Length; ++i) {
      var index = BinaryPrimitives.ReadUInt16LittleEndian(stored[(i * 2)..]);
      var colour = index < palette.Length ? palette[index] : default;
      (colours[i * entrySize], colours[i * entrySize + 1], colours[i * entrySize + 2]) = (colour.B, colour.G, colour.R);
    }

    return colours;
  }

  private static RawImage _Decode32(ReadOnlySpan<byte> bits, int width, int height, bool premultiplied) {
    var rows = Math.Abs(height);
    if ((long)width * rows * 4 > bits.Length)
      throw new InvalidDataException($"A picture of {width}x{rows} at 32 bits needs more than the {bits.Length} bytes the metafile holds for it.");

    var pixels = new byte[width * rows * 4];
    for (var y = 0; y < rows; ++y) {
      var from = bits.Slice((height > 0 ? rows - 1 - y : y) * width * 4, width * 4);
      for (var x = 0; x < from.Length; x += 4)
        _Place(pixels, y * width * 4 + x, from[x + 2], from[x + 1], from[x], premultiplied ? from[x + 3] : (byte)255, premultiplied);
    }

    return _Image(width, rows, pixels);
  }

  /// <summary>Decodes a picture file inside a record.</summary>
  /// <remarks>
  /// Only the formats GDI+ itself embeds are asked. A metafile found here is played by the caller
  /// instead, which knows how deep they are nested already.
  /// </remarks>
  public static RawImage Compressed(ReadOnlySpan<byte> data) {
    var bytes = data.ToArray();
    var format = FormatRegistry.DetectFromBytes(bytes);
    if (format is not (ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Gif or ImageFormat.Bmp or ImageFormat.Tiff))
      throw new InvalidDataException("A picture inside the metafile is not one of PNG, JPEG, GIF, BMP and TIFF.");

    return _ToRgba(FormatRegistry.Read(bytes) ?? throw new InvalidDataException($"The {format} picture inside the metafile cannot be read."));
  }

  /// <summary>Decodes an older metafile, of which the picture it carries is read.</summary>
  public static RawImage Windows(ReadOnlySpan<byte> data) => _ToRgba(WmfFile.ToRawImage(WmfReader.FromSpan(data)));

  /// <summary>Decodes the plain pixels of an EMF+ bitmap.</summary>
  /// <param name="data">The palette, where the format has one, and the pixels from the top down.</param>
  /// <param name="width">The width in pixels.</param>
  /// <param name="height">The height in pixels.</param>
  /// <param name="stride">The bytes from one row to the next.</param>
  /// <param name="format">The GDI+ number of the pixel format.</param>
  public static RawImage Pixels(ReadOnlySpan<byte> data, int width, int height, int stride, uint format) {
    var depth = (int)(format >> 8 & 0xFF);
    if (width <= 0 || height <= 0 || (long)width * height > _MaximumPixels)
      throw new InvalidDataException($"A picture in the metafile states a size of {width}x{height}.");

    Rgba32[] palette = [];
    var cursor = new EmfCursor(data);
    if ((format & 0x00010000) != 0) {
      cursor.Skip(4);
      palette = new Rgba32[cursor.Count(4)];
      for (var i = 0; i < palette.Length; ++i)
        palette[i] = cursor.Argb();
    }

    var rowBytes = ((long)width * depth + 7) / 8;
    var bits = cursor.Rest();
    if (depth == 0 || Math.Abs((long)stride) < rowBytes || Math.Abs((long)stride) * (height - 1) + rowBytes > bits.Length)
      throw new InvalidDataException($"A picture of {width}x{height} at {depth} bits needs more than the {bits.Length} bytes the metafile holds for it.");

    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y) {
      var row = bits[((stride < 0 ? height - 1 - y : y) * Math.Abs(stride))..];
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 4;
        switch (format) {
          case 0x00030101:
          case 0x00030402:
          case 0x00030803: {
            var index = row[x * depth / 8] >> (8 - depth - x * depth % 8) & ((1 << depth) - 1);
            var colour = index < palette.Length ? palette[index] : new(0, 0, 0, 255);
            _Place(pixels, at, colour.R, colour.G, colour.B, colour.A, false);
            break;
          }
          case 0x00101004: // 16-bit grey
            _Place(pixels, at, row[x * 2 + 1], row[x * 2 + 1], row[x * 2 + 1], 255, false);
            break;
          case 0x00021005: // 5-5-5
          case 0x00061007: { // 1-5-5-5
            var value = BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]);
            _Place(pixels, at, _Five(value >> 10), _Five(value >> 5), _Five(value), format == 0x00061007 && value < 0x8000 ? (byte)0 : (byte)255, false);
            break;
          }
          case 0x00021006: { // 5-6-5
            var value = BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]);
            _Place(pixels, at, _Five(value >> 11), (byte)((value >> 3 & 0xFC) | (value >> 9 & 3)), _Five(value), 255, false);
            break;
          }
          case 0x00021808: // 24-bit
            _Place(pixels, at, row[x * 3 + 2], row[x * 3 + 1], row[x * 3], 255, false);
            break;
          case 0x00022009: // 32-bit without alpha
            _Place(pixels, at, row[x * 4 + 2], row[x * 4 + 1], row[x * 4], 255, false);
            break;
          case 0x0026200A: // 32-bit with alpha
          case 0x000E200B: // the same, multiplied by it
            _Place(pixels, at, row[x * 4 + 2], row[x * 4 + 1], row[x * 4], row[x * 4 + 3], format == 0x000E200B);
            break;
          case 0x0010300C: // 48-bit
            _Place(pixels, at, _Linear(row, x * 6 + 4, 0x2000), _Linear(row, x * 6 + 2, 0x2000), _Linear(row, x * 6, 0x2000), 255, false);
            break;
          case 0x0034400D: // 64-bit with alpha
          case 0x001A400E: { // the same, multiplied by it
            var alpha = Math.Clamp(BinaryPrimitives.ReadInt16LittleEndian(row[(x * 8 + 6)..]) / 8192.0, 0, 1);
            var full = format == 0x001A400E ? Math.Max(alpha * 0x2000, 1) : 0x2000;
            _Place(pixels, at, _Linear(row, x * 8 + 4, full), _Linear(row, x * 8 + 2, full), _Linear(row, x * 8, full), (byte)Math.Round(alpha * 255), false);
            break;
          }
          default:
            throw new NotSupportedException($"A picture in the metafile has the GDI+ pixel format 0x{format:X8}, which is not known.");
        }
      }
    }

    return _Image(width, height, pixels);
  }

  private static byte _Five(int value) => (byte)((value & 31) << 3 | (value & 31) >> 2);

  /// <summary>A channel of the deep formats, which hold linear light with 0x2000 for one.</summary>
  private static byte _Linear(ReadOnlySpan<byte> row, int at, double full) {
    var value = Math.Clamp(BinaryPrimitives.ReadInt16LittleEndian(row[at..]) / full, 0, 1);
    return (byte)Math.Round(255 * (value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055));
  }

  private static void _Place(byte[] pixels, int at, byte r, byte g, byte b, byte a, bool premultiplied) {
    if (premultiplied && a is > 0 and < 255)
      (r, g, b) = (Divide(r), Divide(g), Divide(b));

    (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (r, g, b, a);
    return;

    byte Divide(byte value) => (byte)Math.Min(255, (value * 255 + a / 2) / a);
  }

  private static RawImage _Image(int width, int height, byte[] pixels) => new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };

  private static RawImage _ToRgba(RawImage image) => image.Format == PixelFormat.Rgba32 ? image : PixelConverter.Convert(image, PixelFormat.Rgba32);
}
