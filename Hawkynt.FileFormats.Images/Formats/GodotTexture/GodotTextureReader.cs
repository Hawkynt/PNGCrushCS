using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.GodotTexture;

/// <summary>Reads Godot <c>.ctex</c> (GST2) and <c>.stex</c> (GDST) textures.</summary>
public static class GodotTextureReader {

  /// <summary>GST2: magic, version, width, height, format flags, mipmap limit, three reserved words.</summary>
  internal const int Godot4HeaderSize = 36;

  /// <summary>Godot 4's inner image header: data format, 16-bit width and height, mipmaps, image format.</summary>
  internal const int Godot4ImageHeaderSize = 16;

  /// <summary>GDST: magic, width, custom width, height, custom height (16 bits each), texture flags, format word.</summary>
  internal const int Godot3HeaderSize = 20;

  /// <summary>The only GST2 version Godot 4 reads (<c>FORMAT_VERSION</c>).</summary>
  internal const uint Godot4Version = 1;

  /// <summary>Godot's <c>Image::MAX_WIDTH</c> and <c>MAX_HEIGHT</c>.</summary>
  internal const int MaxDimension = 1 << 24;

  /// <summary>Godot's <c>Image::MAX_PIXELS</c>.</summary>
  internal const long MaxPixels = 1L << 28;

  /// <summary>Embedded PNG and WebP pictures are refused above WebP's own limit, before they are decoded.</summary>
  internal const int MaxEmbeddedDimension = 16384;

  /// <summary>The fields <see cref="GodotTextureFile.ReadImageInfo"/> needs.</summary>
  internal readonly record struct Header(int Width, int Height, GodotDataFormat DataFormat, GodotImageFormat ImageFormat);

  public static GodotTextureFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Godot texture file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GodotTextureFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GodotTextureFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GodotTextureFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length >= 4 && data.StartsWith("GST2"u8))
      return _ReadGodot4(data);
    if (data.Length >= 4 && data.StartsWith("GDST"u8))
      return _ReadGodot3(data);
    if (data.Length >= 4 && (data.StartsWith("GSTL"u8) || data.StartsWith("GD3T"u8) || data.StartsWith("GDAT"u8)))
      throw new NotSupportedException($"Godot layered and 3D textures ('{(char)data[0]}{(char)data[1]}{(char)data[2]}{(char)data[3]}') are not read; only GST2 and GDST are.");

    throw new InvalidDataException("Not a Godot texture: the file starts with neither GST2 nor GDST.");
  }

  /// <summary>The size and storage of a texture from its first bytes, or null when they are not a valid header.</summary>
  internal static Header? ReadHeader(ReadOnlySpan<byte> data) {
    try {
      if (data.StartsWith("GST2"u8) && data.Length >= Godot4HeaderSize + Godot4ImageHeaderSize) {
        var inner = data[Godot4HeaderSize..];
        _Godot4Size(data);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(inner[4..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(inner[6..]);
        var dataFormat = _DataFormat(BinaryPrimitives.ReadUInt32LittleEndian(inner));
        if (width == 0 || height == 0)
          return null;
        return new(width, height, dataFormat, _Godot4Format(BinaryPrimitives.ReadUInt32LittleEndian(inner[12..])));
      }

      if (data.StartsWith("GDST"u8) && data.Length >= Godot3HeaderSize) {
        var (width, height, _, _) = _Godot3Size(data);
        var word = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        return new(width, height, _Godot3DataFormat(word), GodotImageFormats.FromGodot3((int)(word & GodotTextureFile.Godot3FormatMask)));
      }
    } catch (InvalidDataException) {
    }

    return null;
  }

  private static GodotTextureFile _ReadGodot4(ReadOnlySpan<byte> data) {
    if (data.Length < Godot4HeaderSize + Godot4ImageHeaderSize)
      throw new InvalidDataException("The GST2 header is truncated.");

    var version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (version != Godot4Version)
      throw new InvalidDataException($"GST2 version {version} is not known; Godot 4 reads version {Godot4Version}.");

    var (width, height) = _Godot4Size(data);
    var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var limit = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);

    var inner = data[Godot4HeaderSize..];
    var dataFormat = _DataFormat(BinaryPrimitives.ReadUInt32LittleEndian(inner));
    int innerWidth = BinaryPrimitives.ReadUInt16LittleEndian(inner[4..]);
    int innerHeight = BinaryPrimitives.ReadUInt16LittleEndian(inner[6..]);
    var mipmaps = BinaryPrimitives.ReadUInt32LittleEndian(inner[8..]);
    var format = _Godot4Format(BinaryPrimitives.ReadUInt32LittleEndian(inner[12..]));

    // The outer size is what the texture reports (a size override when it differs); the inner one sizes the data.
    if (innerWidth == 0 || innerHeight == 0)
      throw new InvalidDataException($"The GST2 image header gives no area ({innerWidth}×{innerHeight}).");
    if (mipmaps > 31)
      throw new InvalidDataException($"A GST2 texture cannot have {mipmaps} mip levels.");

    var body = data[(Godot4HeaderSize + Godot4ImageHeaderSize)..];
    List<byte[]> payloads = [];
    switch (dataFormat) {
      case GodotDataFormat.Png or GodotDataFormat.WebP:
        _ReadSized(body, (int)mipmaps + 1, payloads);
        _CheckEmbedded(dataFormat, payloads[0], innerWidth, innerHeight);
        break;
      case GodotDataFormat.BasisUniversal:
        _ReadSized(body, 1, payloads);
        break;
      default:
        payloads.Add(_RawLevels(body, format, innerWidth, innerHeight));
        break;
    }

    return new() {
      EngineVersion = 4, Width = width, Height = height, StoredWidth = innerWidth, StoredHeight = innerHeight, FormatFlags = flags, MipmapLimit = limit,
      DataFormat = dataFormat, ImageFormat = format, Mipmaps = (int)mipmaps, Payloads = payloads,
    };
  }

  private static GodotTextureFile _ReadGodot3(ReadOnlySpan<byte> data) {
    if (data.Length < Godot3HeaderSize)
      throw new InvalidDataException("The GDST header is truncated.");

    var (width, height, customWidth, customHeight) = _Godot3Size(data);
    var textureFlags = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    var word = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var dataFormat = _Godot3DataFormat(word);
    var format = GodotImageFormats.FromGodot3((int)(word & GodotTextureFile.Godot3FormatMask));

    var body = data[Godot3HeaderSize..];
    List<byte[]> payloads = [];
    var mipmaps = 0;
    if (dataFormat is GodotDataFormat.Png or GodotDataFormat.WebP) {
      if (body.Length < 4)
        throw new InvalidDataException("The GDST mip count is truncated.");

      var count = BinaryPrimitives.ReadUInt32LittleEndian(body);
      if (count is 0 or > 32)
        throw new InvalidDataException($"A GDST texture cannot hold {count} embedded pictures.");

      _ReadSized(body[4..], (int)count, payloads);
      _CheckEmbedded(dataFormat, payloads[0], width, height);
      mipmaps = (int)count - 1;
    } else {
      payloads.Add(_RawLevels(body, format, width, height));
    }

    return new() {
      EngineVersion = 3, Width = width, Height = height, StoredWidth = width, StoredHeight = height, CustomWidth = customWidth, CustomHeight = customHeight,
      TextureFlags = textureFlags, FormatFlags = word, DataFormat = dataFormat, ImageFormat = format,
      Mipmaps = mipmaps, Payloads = payloads,
    };
  }

  private static (int Width, int Height) _Godot4Size(ReadOnlySpan<byte> data) {
    var width = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    if (width is 0 or > MaxDimension || height is 0 or > MaxDimension || (long)width * height > MaxPixels)
      throw new InvalidDataException($"A GST2 texture of {width}×{height} is outside Godot's limits.");
    return ((int)width, (int)height);
  }

  private static (int Width, int Height, int CustomWidth, int CustomHeight) _Godot3Size(ReadOnlySpan<byte> data) {
    int width = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    int customWidth = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    int customHeight = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException($"A GDST texture of {width}×{height} has no area.");
    return (width, height, customWidth, customHeight);
  }

  private static GodotDataFormat _DataFormat(uint value) => value <= 3
    ? (GodotDataFormat)value
    : throw new InvalidDataException($"Godot data format {value} does not exist.");

  private static GodotDataFormat _Godot3DataFormat(uint word) => (word & GodotTextureFile.Godot3FlagPng) != 0
    ? GodotDataFormat.Png
    : (word & GodotTextureFile.Godot3FlagWebP) != 0 ? GodotDataFormat.WebP : GodotDataFormat.Image;

  private static GodotImageFormat _Godot4Format(uint value) => GodotImageFormats.IsGodot4((int)Math.Min(value, int.MaxValue))
    ? (GodotImageFormat)value
    : throw new InvalidDataException($"Godot 4 image format {value} does not exist.");

  /// <summary>Reads <paramref name="count"/> length-prefixed payloads, each bounded by what remains.</summary>
  private static void _ReadSized(ReadOnlySpan<byte> body, int count, List<byte[]> payloads) {
    var at = 0;
    for (var i = 0; i < count; ++i) {
      if (at + 4 > body.Length)
        throw new InvalidDataException($"The size of embedded picture {i} is truncated.");

      var size = BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);
      at += 4;
      if (size > (uint)(body.Length - at))
        throw new InvalidDataException($"Embedded picture {i} claims {size} bytes but only {body.Length - at} remain.");

      payloads.Add(body.Slice(at, (int)size).ToArray());
      at += (int)size;
    }
  }

  /// <summary>Raw texels run to the end of the file; the largest level must be complete.</summary>
  private static byte[] _RawLevels(ReadOnlySpan<byte> body, GodotImageFormat format, int width, int height) {
    var needed = GodotImageFormats.LevelBytes(format, width, height);
    if (needed > body.Length)
      throw new InvalidDataException($"A {width}×{height} {format} texture needs {needed} bytes but only {body.Length} are stored.");
    return body.ToArray();
  }

  /// <summary>Checks an embedded picture's own size against the header before it is decoded.</summary>
  private static void _CheckEmbedded(GodotDataFormat dataFormat, byte[] payload, int width, int height) {
    if (width > MaxEmbeddedDimension || height > MaxEmbeddedDimension)
      throw new InvalidDataException($"An embedded {dataFormat} picture of {width}×{height} is larger than {MaxEmbeddedDimension} on a side.");
    if (dataFormat != GodotDataFormat.Png)
      return;

    // "PNG ", the 8-byte signature, IHDR's length and type, then the big-endian width and height.
    if (payload.Length < 4 + 8 + 8 + 8 || !payload.AsSpan().StartsWith("PNG "u8))
      throw new InvalidDataException("A Godot PNG payload must start with the \"PNG \" tag and a PNG header.");

    var ihdrWidth = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(20));
    var ihdrHeight = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(24));
    if (ihdrWidth != width || ihdrHeight != height)
      throw new InvalidDataException($"The embedded PNG is {ihdrWidth}×{ihdrHeight} but the Godot header says {width}×{height}.");
  }
}
