using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Bntx;

/// <summary>Reads Nintendo Switch BNTX texture archives from bytes, streams, or file paths.</summary>
public static class BntxReader {

  /// <summary>Bytes of the file header and the texture container header.</summary>
  internal const int HeaderSize = 0x58;

  /// <summary>Bytes of a BRTI block up to its mipmap address table.</summary>
  internal const int TextureInfoSize = 0x2A0;

  public static BntxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("BNTX file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static BntxFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static BntxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Checks the file header and the container header and returns the texture count and the pointer-table offset.</summary>
  private static (int Count, int Table, string Platform) _ReadHeaders(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith("BNTX\0\0\0\0"u8))
      throw new InvalidDataException("Not a BNTX file: the magic BNTX is missing.");

    if (data[0x0C] == 0xFE && data[0x0D] == 0xFF)
      throw new InvalidDataException("A big-endian BNTX file is not supported; Switch files are little-endian.");

    if (data[0x0C] != 0xFF || data[0x0D] != 0xFE)
      throw new InvalidDataException($"BNTX byte-order mark {data[0x0C]:X2} {data[0x0D]:X2} is neither order.");

    var platform = Encoding.ASCII.GetString(data.Slice(0x20, 4));
    if (platform is not ("NX  " or "Ounc" or "OUNC"))
      throw new InvalidDataException($"BNTX platform '{platform.TrimEnd()}' is not supported; only the Switch (NX) and Switch 2 (Ounc) tile their textures this way.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[0x24..]);
    var table = BinaryPrimitives.ReadUInt64LittleEndian(data[0x28..]);
    if (table > (ulong)data.Length || count > ((ulong)data.Length - table) / 8)
      throw new InvalidDataException($"A BNTX table of {count} texture pointers at 0x{table:X} does not fit in the {data.Length}-byte file.");

    return ((int)count, (int)table, platform);
  }

  private static int _Offset(ReadOnlySpan<byte> data, int at, int need, string what) {
    var value = BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
    if (value > (ulong)data.Length || (ulong)need > (ulong)data.Length - value)
      throw new InvalidDataException($"The {what} at 0x{value:X} runs past the end of the {data.Length}-byte file.");

    return (int)value;
  }

  /// <summary>The texture count and the format and size of the first texture.</summary>
  internal static (int Count, uint Format, int Width, int Height) ReadFirstTexture(ReadOnlySpan<byte> data) {
    var (count, table, _) = _ReadHeaders(data);
    if (count == 0)
      throw new InvalidDataException("The BNTX file holds no texture.");

    var info = data[_Offset(data, table, 0x30, "texture block")..];
    return (count, BinaryPrimitives.ReadUInt32LittleEndian(info[0x1C..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(info[0x24..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(info[0x28..]));
  }

  public static BntxFile FromSpan(ReadOnlySpan<byte> data) {
    var (count, table, platform) = _ReadHeaders(data);
    if (count == 0)
      throw new InvalidDataException("The BNTX file holds no texture.");

    var textures = new BntxTexture[count];
    for (var i = 0; i < count; ++i)
      textures[i] = _ReadTexture(data, _Offset(data, table + i * 8, TextureInfoSize, $"block of texture {i}"), i);

    return new() {
      Name = _ReadString(data, BinaryPrimitives.ReadUInt32LittleEndian(data[0x10..]) - 2L) ?? string.Empty,
      Platform = platform,
      VersionMicro = data[0x08],
      VersionMinor = data[0x09],
      VersionMajor = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0A..]),
      AlignmentShift = data[0x0E],
      Textures = textures,
    };
  }

  private static BntxTexture _ReadTexture(ReadOnlySpan<byte> data, int at, int index) {
    var block = data.Slice(at, TextureInfoSize);
    if (!block.StartsWith("BRTI"u8))
      throw new InvalidDataException($"Texture {index} does not start with a BRTI block.");

    var mipCount = BinaryPrimitives.ReadUInt16LittleEndian(block[0x16..]);
    var width = BinaryPrimitives.ReadUInt32LittleEndian(block[0x24..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(block[0x28..]);
    var depth = BinaryPrimitives.ReadUInt32LittleEndian(block[0x2C..]);
    var arrayLength = BinaryPrimitives.ReadUInt32LittleEndian(block[0x30..]);
    var imageSize = BinaryPrimitives.ReadUInt32LittleEndian(block[0x50..]);
    if (width is 0 or > BntxFile.MaxDimension || height is 0 or > BntxFile.MaxDimension)
      throw new InvalidDataException($"Texture {index} of {width}x{height} is no size; sides run from 1 to {BntxFile.MaxDimension}.");

    if (mipCount is 0 or > 15 || 1 << (mipCount - 1) > Math.Max(width, height))
      throw new InvalidDataException($"Texture {index} of {width}x{height} cannot have {mipCount} levels.");

    if (depth is 0 or > BntxFile.MaxDimension || arrayLength is 0 or > 2048)
      throw new InvalidDataException($"Texture {index} has a depth of {depth} and {arrayLength} layers, which no texture has.");

    var table = _Offset(data, at + 0x70, mipCount * 8, $"mipmap table of texture {index}");
    var first = BinaryPrimitives.ReadUInt64LittleEndian(data[table..]);
    if (first > (ulong)data.Length || imageSize > (ulong)data.Length - first)
      throw new InvalidDataException($"The {imageSize} bytes of image data of texture {index} at 0x{first:X} run past the end of the {data.Length}-byte file.");

    var offsets = new long[mipCount];
    for (var level = 0; level < mipCount; ++level) {
      var address = BinaryPrimitives.ReadUInt64LittleEndian(data[(table + level * 8)..]);
      if (address < first || address - first > imageSize)
        throw new InvalidDataException($"Level {level} of texture {index} at 0x{address:X} lies outside its image data.");

      offsets[level] = (long)(address - first);
    }

    var texture = new BntxTexture {
      Name = _ReadString(data, (long)BinaryPrimitives.ReadUInt64LittleEndian(block[0x60..])) ?? string.Empty,
      Flags = block[0x10],
      StorageDimension = block[0x11],
      TileMode = BinaryPrimitives.ReadUInt16LittleEndian(block[0x12..]),
      Swizzle = BinaryPrimitives.ReadUInt16LittleEndian(block[0x14..]),
      SampleCount = BinaryPrimitives.ReadUInt16LittleEndian(block[0x18..]),
      Format = BinaryPrimitives.ReadUInt32LittleEndian(block[0x1C..]),
      UsageFlags = BinaryPrimitives.ReadUInt32LittleEndian(block[0x20..]),
      Width = (int)width,
      Height = (int)height,
      Depth = (int)depth,
      ArrayLength = (int)arrayLength,
      PackagedLayout = BinaryPrimitives.ReadUInt64LittleEndian(block[0x34..]),
      Reserved = block.Slice(0x3C, 20).ToArray(),
      Alignment = BinaryPrimitives.ReadUInt32LittleEndian(block[0x54..]),
      ChannelMapping = block.Slice(0x58, 4).ToArray(),
      ImageDimension = block[0x5C],
      Data = data.Slice((int)first, (int)imageSize).ToArray(),
      MipOffsets = offsets,
    };

    if (texture.TileMode > 1)
      throw new InvalidDataException($"Texture {index} has tile mode {texture.TileMode}; only block linear (0) and pitch linear (1) exist.");

    if (BntxPixelFormat.TryDescribe(texture.Format, out _, out _, out _, out _) && texture.StorageDimension != 3 && depth == 1)
      BntxLayout.Validate(texture);

    return texture;
  }

  /// <summary>A string-pool entry: a 16-bit length, then the characters; <c>null</c> when outside the file.</summary>
  private static string? _ReadString(ReadOnlySpan<byte> data, long at) {
    if (at <= 0 || at > data.Length - 2)
      return null;

    var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)at..]);
    return length > data.Length - at - 2 ? null : Encoding.UTF8.GetString(data.Slice((int)at + 2, length));
  }
}
