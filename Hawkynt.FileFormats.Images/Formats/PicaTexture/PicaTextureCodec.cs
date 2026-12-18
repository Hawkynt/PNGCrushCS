using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.PicaTexture;

/// <summary>Converts between Nintendo 3DS PICA200 tiled texel data and top-down RGBA32 pixels.</summary>
/// <remarks>
/// <para>
/// The GPU reads textures in 8x8 tiles, the tiles in rows from the top of the picture, and the 64
/// texels of a tile in Morton (Z) order. ETC1 textures keep the same tiles but hold four 4x4 blocks
/// per tile in Z order, each block a little-endian 64-bit word; ETC1A4 puts a 64-bit block of 4-bit
/// alpha in front of each colour block.
/// </para>
/// <para>
/// Converted from SPICA's <c>TextureConverter</c> and <c>TextureCompression</c> (public domain, see
/// THIRD-PARTY-NOTICE.PicaTexture.txt). The colour of the alpha-only formats follows the hardware and
/// PVRTexTool rather than SPICA: A8 and A4 read as black with that alpha.
/// </para>
/// </remarks>
public static class PicaTextureCodec {

  /// <summary>The texel a position in a tile's data stands for, as <c>y * 8 + x</c>; SPICA's table.</summary>
  private static readonly byte[] _TileOrder = [
     0,  1,  8,  9,  2,  3, 10, 11,
    16, 17, 24, 25, 18, 19, 26, 27,
     4,  5, 12, 13,  6,  7, 14, 15,
    20, 21, 28, 29, 22, 23, 30, 31,
    32, 33, 40, 41, 34, 35, 42, 43,
    48, 49, 56, 57, 50, 51, 58, 59,
    36, 37, 44, 45, 38, 39, 46, 47,
    52, 53, 60, 61, 54, 55, 62, 63,
  ];

  /// <summary>The side of a tile in texels; every stored dimension is a multiple of it.</summary>
  public const int TileSize = 8;

  /// <summary>Whether <paramref name="format"/> is one of the fourteen formats the GPU defines.</summary>
  public static bool IsDefined(PicaTextureFormat format) => (byte)format <= (byte)PicaTextureFormat.Etc1A4;

  /// <summary>Whether <see cref="Encode"/> can produce <paramref name="format"/>; ETC1 needs an encoder this package lacks.</summary>
  public static bool CanEncode(PicaTextureFormat format) => (byte)format < (byte)PicaTextureFormat.Etc1;

  /// <summary>RGB8 when every pixel of the picture is opaque, otherwise RGBA8: the smallest lossless choice.</summary>
  public static PicaTextureFormat LosslessFormat(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var rgba = image.ToRgba32();
    for (var i = 3; i < rgba.Length; i += 4)
      if (rgba[i] != 0xFF)
        return PicaTextureFormat.Rgba8;

    return PicaTextureFormat.Rgb8;
  }

  /// <summary>Bits each texel takes in the stored data.</summary>
  public static int BitsPerPixel(PicaTextureFormat format) => format switch {
    PicaTextureFormat.Rgba8 => 32,
    PicaTextureFormat.Rgb8 => 24,
    PicaTextureFormat.Rgba5551 or PicaTextureFormat.Rgb565 or PicaTextureFormat.Rgba4
      or PicaTextureFormat.La8 or PicaTextureFormat.HiLo8 => 16,
    PicaTextureFormat.L8 or PicaTextureFormat.A8 or PicaTextureFormat.La4 or PicaTextureFormat.Etc1A4 => 8,
    PicaTextureFormat.L4 or PicaTextureFormat.A4 or PicaTextureFormat.Etc1 => 4,
    _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a PICA texture format."),
  };

  /// <summary>Bytes a <paramref name="width"/> by <paramref name="height"/> texture takes; both must be multiples of 8.</summary>
  public static long DataSize(int width, int height, PicaTextureFormat format)
    => (long)width * height * BitsPerPixel(format) / 8;

  /// <summary>The stored size for a visible dimension: the next power of two, at least one tile.</summary>
  public static int StoredDimension(int visible) {
    var size = TileSize;
    while (size < visible)
      size <<= 1;

    return size;
  }

  /// <summary>Decodes a whole tiled texture into top-down RGBA32.</summary>
  /// <param name="data">The texel data; it may be longer than the texture.</param>
  /// <param name="width">Stored width in texels, a positive multiple of 8.</param>
  /// <param name="height">Stored height in texels, a positive multiple of 8.</param>
  /// <param name="format">The texel format.</param>
  public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height, PicaTextureFormat format) {
    _CheckGeometry(width, height);
    var size = DataSize(width, height, format);
    if (data.Length < size)
      throw new InvalidDataException($"PICA {format} texture of {width}x{height} needs {size} bytes but only {data.Length} are present.");

    var output = new byte[width * height * 4];
    if (format is PicaTextureFormat.Etc1 or PicaTextureFormat.Etc1A4)
      _DecodeEtc1(data, width, height, format == PicaTextureFormat.Etc1A4, output);
    else
      _DecodeTexels(data, width, height, format, output);

    return output;
  }

  /// <summary>Encodes top-down RGBA32 into a tiled texture of one of the uncompressed formats.</summary>
  /// <param name="rgba">Top-down RGBA32 pixels, <paramref name="width"/> by <paramref name="height"/>.</param>
  /// <param name="width">Stored width in texels, a positive multiple of 8.</param>
  /// <param name="height">Stored height in texels, a positive multiple of 8.</param>
  /// <param name="format">Any format but ETC1 and ETC1A4.</param>
  public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height, PicaTextureFormat format) {
    _CheckGeometry(width, height);
    if (!CanEncode(format))
      throw new NotSupportedException($"Encoding PICA {format} is not supported: this package has no ETC1 encoder.");
    if (rgba.Length < (long)width * height * 4)
      throw new ArgumentException("Not enough RGBA pixels for the texture.", nameof(rgba));

    var output = new byte[DataSize(width, height, format)];
    var texel = 0;
    for (var ty = 0; ty < height; ty += TileSize)
    for (var tx = 0; tx < width; tx += TileSize)
    for (var i = 0; i < 64; ++i, ++texel) {
      var linear = _TileOrder[i];
      var source = ((ty + (linear >> 3)) * width + tx + (linear & 7)) * 4;
      _EncodeTexel(rgba.Slice(source, 4), output, texel, format);
    }

    return output;
  }

  /// <summary>Places a top-down RGBA32 picture in a larger stored area, repeating its last column and row.</summary>
  public static byte[] Pad(ReadOnlySpan<byte> rgba, int width, int height, int storedWidth, int storedHeight) {
    var output = new byte[storedWidth * storedHeight * 4];
    for (var y = 0; y < storedHeight; ++y) {
      var sourceRow = rgba.Slice(Math.Min(y, height - 1) * width * 4, width * 4);
      var targetRow = output.AsSpan(y * storedWidth * 4, storedWidth * 4);
      sourceRow.CopyTo(targetRow);
      for (var x = width; x < storedWidth; ++x)
        sourceRow[^4..].CopyTo(targetRow[(x * 4)..]);
    }

    return output;
  }

  /// <summary>Cuts the visible top-left <paramref name="width"/> by <paramref name="height"/> out of a stored RGBA32 area.</summary>
  public static byte[] Crop(byte[] rgba, int storedWidth, int width, int height) {
    if (width == storedWidth && rgba.Length == width * height * 4)
      return rgba;

    var output = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      rgba.AsSpan(y * storedWidth * 4, width * 4).CopyTo(output.AsSpan(y * width * 4));

    return output;
  }

  private static void _CheckGeometry(int width, int height) {
    if (width <= 0 || height <= 0 || width % TileSize != 0 || height % TileSize != 0)
      throw new InvalidDataException($"PICA texture dimensions {width}x{height} are not positive multiples of {TileSize}.");
  }

  private static void _DecodeTexels(ReadOnlySpan<byte> data, int width, int height, PicaTextureFormat format, byte[] output) {
    var texel = 0;
    for (var ty = 0; ty < height; ty += TileSize)
    for (var tx = 0; tx < width; tx += TileSize)
    for (var i = 0; i < 64; ++i, ++texel) {
      var linear = _TileOrder[i];
      var target = ((ty + (linear >> 3)) * width + tx + (linear & 7)) * 4;
      _DecodeTexel(data, texel, format, output.AsSpan(target, 4));
    }
  }

  private static void _DecodeTexel(ReadOnlySpan<byte> data, int texel, PicaTextureFormat format, Span<byte> pixel) {
    switch (format) {
      case PicaTextureFormat.Rgba8: {
        var at = texel * 4;
        _Set(pixel, data[at + 3], data[at + 2], data[at + 1], data[at]);
        break;
      }
      case PicaTextureFormat.Rgb8: {
        var at = texel * 3;
        _Set(pixel, data[at + 2], data[at + 1], data[at], 0xFF);
        break;
      }
      case PicaTextureFormat.Rgba5551: {
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data[(texel * 2)..]);
        _Set(pixel, _Expand5(value >> 11), _Expand5(value >> 6), _Expand5(value >> 1), (value & 1) * 0xFF);
        break;
      }
      case PicaTextureFormat.Rgb565: {
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data[(texel * 2)..]);
        var g = (value >> 5) & 0x3F;
        _Set(pixel, _Expand5(value >> 11), (g * 255 + 31) / 63, _Expand5(value), 0xFF);
        break;
      }
      case PicaTextureFormat.Rgba4: {
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data[(texel * 2)..]);
        _Set(pixel, _Expand4(value >> 12), _Expand4(value >> 8), _Expand4(value >> 4), _Expand4(value));
        break;
      }
      case PicaTextureFormat.La8: {
        var at = texel * 2;
        _Set(pixel, data[at + 1], data[at + 1], data[at + 1], data[at]);
        break;
      }
      case PicaTextureFormat.HiLo8: {
        var at = texel * 2;
        _Set(pixel, data[at + 1], data[at], 0, 0xFF);
        break;
      }
      case PicaTextureFormat.L8:
        _Set(pixel, data[texel], data[texel], data[texel], 0xFF);
        break;
      case PicaTextureFormat.A8:
        _Set(pixel, 0, 0, 0, data[texel]);
        break;
      case PicaTextureFormat.La4: {
        var value = data[texel];
        var l = _Expand4(value >> 4);
        _Set(pixel, l, l, l, _Expand4(value));
        break;
      }
      case PicaTextureFormat.L4: {
        var l = _Expand4(data[texel >> 1] >> ((texel & 1) << 2));
        _Set(pixel, l, l, l, 0xFF);
        break;
      }
      case PicaTextureFormat.A4:
        _Set(pixel, 0, 0, 0, _Expand4(data[texel >> 1] >> ((texel & 1) << 2)));
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(format), format, "Not an uncompressed PICA texture format.");
    }
  }

  private static void _EncodeTexel(ReadOnlySpan<byte> pixel, byte[] output, int texel, PicaTextureFormat format) {
    int r = pixel[0], g = pixel[1], b = pixel[2], a = pixel[3];
    switch (format) {
      case PicaTextureFormat.Rgba8: {
        var at = texel * 4;
        output[at] = (byte)a;
        output[at + 1] = (byte)b;
        output[at + 2] = (byte)g;
        output[at + 3] = (byte)r;
        break;
      }
      case PicaTextureFormat.Rgb8: {
        var at = texel * 3;
        output[at] = (byte)b;
        output[at + 1] = (byte)g;
        output[at + 2] = (byte)r;
        break;
      }
      case PicaTextureFormat.Rgba5551:
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(texel * 2),
          (ushort)(_Quantize(r, 31) << 11 | _Quantize(g, 31) << 6 | _Quantize(b, 31) << 1 | (a >= 0x80 ? 1 : 0)));
        break;
      case PicaTextureFormat.Rgb565:
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(texel * 2),
          (ushort)(_Quantize(r, 31) << 11 | _Quantize(g, 63) << 5 | _Quantize(b, 31)));
        break;
      case PicaTextureFormat.Rgba4:
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(texel * 2),
          (ushort)(_Quantize(r, 15) << 12 | _Quantize(g, 15) << 8 | _Quantize(b, 15) << 4 | _Quantize(a, 15)));
        break;
      case PicaTextureFormat.La8:
        output[texel * 2] = (byte)a;
        output[texel * 2 + 1] = _Luma(r, g, b);
        break;
      case PicaTextureFormat.HiLo8:
        output[texel * 2] = (byte)g;
        output[texel * 2 + 1] = (byte)r;
        break;
      case PicaTextureFormat.L8:
        output[texel] = _Luma(r, g, b);
        break;
      case PicaTextureFormat.A8:
        output[texel] = (byte)a;
        break;
      case PicaTextureFormat.La4:
        output[texel] = (byte)(_Quantize(_Luma(r, g, b), 15) << 4 | _Quantize(a, 15));
        break;
      case PicaTextureFormat.L4:
        output[texel >> 1] |= (byte)(_Quantize(_Luma(r, g, b), 15) << ((texel & 1) << 2));
        break;
      case PicaTextureFormat.A4:
        output[texel >> 1] |= (byte)(_Quantize(a, 15) << ((texel & 1) << 2));
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(format), format, "Not an uncompressed PICA texture format.");
    }
  }

  private static void _DecodeEtc1(ReadOnlySpan<byte> data, int width, int height, bool hasAlpha, byte[] output) {
    Span<byte> colour = stackalloc byte[8];
    Span<byte> block = stackalloc byte[64];
    var offset = 0;
    for (var ty = 0; ty < height; ty += TileSize)
    for (var tx = 0; tx < width; tx += TileSize)
    for (var quarter = 0; quarter < 4; ++quarter) {
      var alpha = ulong.MaxValue;
      if (hasAlpha) {
        alpha = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
        offset += 8;
      }

      // The shared decoder takes the block in ETC1's own big-endian order.
      for (var i = 0; i < 8; ++i)
        colour[i] = data[offset + 7 - i];
      offset += 8;
      Etc1Decoder.DecodeBlock(colour, block);

      var bx = tx + (quarter & 1) * 4;
      var by = ty + (quarter >> 1) * 4;
      for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x) {
        var source = (y * 4 + x) * 4;
        var target = ((by + y) * width + bx + x) * 4;
        output[target] = block[source];
        output[target + 1] = block[source + 1];
        output[target + 2] = block[source + 2];
        // Alpha nibbles run down each column of the block.
        output[target + 3] = _Expand4((int)(alpha >> ((x * 4 + y) * 4)));
      }
    }
  }

  private static void _Set(Span<byte> pixel, int r, int g, int b, int a) {
    pixel[0] = (byte)r;
    pixel[1] = (byte)g;
    pixel[2] = (byte)b;
    pixel[3] = (byte)a;
  }

  /// <summary>Widens 5 bits by rounding v * 255 / 31, as bclimtool (PVRTexTool) decodes; bit replication is one higher for some values.</summary>
  private static byte _Expand5(int value) => (byte)(((value & 0x1F) * 255 + 15) / 31);

  private static byte _Expand4(int value) => (byte)((value & 0xF) * 0x11);

  private static int _Quantize(int value, int max) => (value * max + 127) / 255;

  private static byte _Luma(int r, int g, int b) => (byte)((r * 299 + g * 587 + b * 114 + 500) / 1000);
}
