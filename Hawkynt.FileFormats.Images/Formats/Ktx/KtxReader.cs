using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Ktx;

/// <summary>Reads KTX files from bytes, streams, or file paths.</summary>
public static class KtxReader {

  public static KtxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("KTX file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static KtxFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static KtxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < KtxHeader.IdentifierSize)
      throw new InvalidDataException("Data too small for a valid KTX file.");

    if (_MatchesIdentifier(data, KtxHeader.Identifier))
      return _ParseKtx1(data.ToArray());

    if (_MatchesIdentifier(data, Ktx2Header.Identifier))
      return _ParseKtx2(data.ToArray());

    throw new InvalidDataException("Invalid KTX identifier.");
  }

  public static KtxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static bool _MatchesIdentifier(ReadOnlySpan<byte> data, byte[] identifier) {
    if (data.Length < identifier.Length)
      return false;

    for (var i = 0; i < identifier.Length; ++i)
      if (data[i] != identifier[i])
        return false;

    return true;
  }

  private static KtxFile _ParseKtx1(byte[] data) {
    if (data.Length < KtxHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid KTX1 file.");

    var header = KtxHeader.ReadFrom(data.AsSpan());
    var isBigEndian = header.Endianness == KtxHeader.EndiannessBE;

    var offset = KtxHeader.StructSize;

    // Read key-value data
    var keyValues = _ReadKeyValues(data, ref offset, header.BytesOfKeyValueData, isBigEndian);

    // Read mip levels
    var mipCount = Math.Max(1, header.NumberOfMipmapLevels);
    // A level takes at least its four-byte size, so the file bounds the count the list is sized for.
    var mipLevels = new List<KtxMipLevel>(Math.Min(mipCount, Math.Max(0, data.Length - offset) / 4 + 1));
    for (var level = 0; level < mipCount; ++level) {
      if (offset + 4 > data.Length)
        break;

      var imageSize = isBigEndian
        ? BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset))
        : BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
      offset += 4;

      // The size is checked before it is allocated: a corrupt one would otherwise ask for gigabytes.
      if (imageSize < 0 || imageSize > data.Length - offset)
        throw new InvalidDataException($"KTX1 level {level} claims {imageSize} bytes; {data.Length - offset} remain in the file.");

      var mipData = new byte[imageSize];
      data.AsSpan(offset, imageSize).CopyTo(mipData.AsSpan(0));

      var mipWidth = Math.Max(1, header.PixelWidth >> level);
      var mipHeight = Math.Max(1, header.PixelHeight >> level);

      mipLevels.Add(new KtxMipLevel { Width = mipWidth, Height = mipHeight, Data = mipData });

      offset += imageSize;
      // Align to 4 bytes
      offset = (offset + 3) & ~3;
    }

    return new KtxFile {
      Width = header.PixelWidth,
      Height = header.PixelHeight,
      Depth = header.PixelDepth,
      Version = KtxVersion.Ktx1,
      MipmapCount = mipCount,
      Faces = header.NumberOfFaces,
      ArrayElements = header.NumberOfArrayElements,
      MipLevels = mipLevels,
      KeyValues = keyValues.Count > 0 ? keyValues : null,
      GlType = header.GlType,
      GlTypeSize = header.GlTypeSize,
      GlFormat = header.GlFormat,
      GlInternalFormat = header.GlInternalFormat,
      GlBaseInternalFormat = header.GlBaseInternalFormat
    };
  }

  /// <summary>Most texels level 0 of a KTX2 file may hold over all its layers, faces and depth slices.</summary>
  internal const long MaxKtx2Texels = 1L << 28;

  private const int _LEVEL_INDEX_ENTRY_SIZE = 24;
  private const int _MAX_LEVELS = 32;

  /// <summary>Reads width, height and image count of a KTX1 or KTX2 file from its header (and level index).</summary>
  internal static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> data) {
    try {
      if (_MatchesIdentifier(data, Ktx2Header.Identifier)) {
        var header = _ReadKtx2Header(data);
        var file = new KtxFile {
          Version = KtxVersion.Ktx2, Width = header.PixelWidth, Height = header.PixelHeight, Depth = header.PixelDepth,
          Faces = header.FaceCount, ArrayElements = header.LayerCount,
          MipLevels = new KtxMipLevel[Math.Max(1, header.LevelCount)],
        };
        var hdr = header.VkFormat is >= Ktx2Images.VkAstc4x4Sfloat and <= Ktx2Images.VkAstc4x4Sfloat + 13;
        var compression = header.SupercompressionScheme switch {
          Ktx2SupercompressionScheme.None => "none",
          Ktx2SupercompressionScheme.BasisLz => "BasisLZ",
          Ktx2SupercompressionScheme.Zstandard => "Zstandard",
          Ktx2SupercompressionScheme.Zlib => "zlib",
          _ => $"scheme {header.SupercompressionScheme}",
        };
        return new ImageInfo(header.PixelWidth, Math.Max(1, header.PixelHeight), hdr ? 64 : 32, hdr ? "RGBA half float" : "RGBA",
          $"VkFormat {header.VkFormat}, {compression}", Ktx2Images.ImageCount(file));
      }

      if (_MatchesIdentifier(data, KtxHeader.Identifier) && data.Length >= KtxHeader.StructSize) {
        var header = KtxHeader.ReadFrom(data);
        return new ImageInfo(header.PixelWidth, Math.Max(1, header.PixelHeight), 32, "RGBA", null, Math.Max(1, header.NumberOfMipmapLevels));
      }
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException) {
    }

    return null;
  }

  private static Ktx2Header _ReadKtx2Header(ReadOnlySpan<byte> data) {
    if (data.Length < Ktx2Header.StructSize)
      throw new InvalidDataException("Data too small for a valid KTX2 file.");

    var header = Ktx2Header.ReadFrom(data);
    if (header.PixelWidth <= 0)
      throw new InvalidDataException("KTX2 pixelWidth must be at least 1.");
    if (header.PixelHeight < 0 || header.PixelDepth < 0 || header.LayerCount < 0)
      throw new InvalidDataException("KTX2 header has a negative dimension.");
    if (header.FaceCount is not (1 or 6))
      throw new InvalidDataException($"KTX2 faceCount must be 1 or 6, not {header.FaceCount}.");
    if (header.LevelCount is < 0 or > _MAX_LEVELS)
      throw new InvalidDataException($"KTX2 levelCount {header.LevelCount} is out of range.");

    var texels = (long)header.PixelWidth * Math.Max(1, header.PixelHeight) * Math.Max(1, header.PixelDepth) * Math.Max(1, header.LayerCount) * header.FaceCount;
    if (texels > MaxKtx2Texels)
      throw new InvalidDataException($"KTX2 texture of {texels} texels exceeds the {MaxKtx2Texels} this reader accepts.");

    return header;
  }

  private static KtxFile _ParseKtx2(byte[] data) {
    var header = _ReadKtx2Header(data);
    var scheme = header.SupercompressionScheme;
    if (scheme is < Ktx2SupercompressionScheme.None or > Ktx2SupercompressionScheme.Zlib)
      throw new NotSupportedException($"KTX2 supercompression scheme {scheme} is not supported (0 none, 1 BasisLZ, 2 Zstandard and 3 zlib are).");

    var levelCount = Math.Max(1, header.LevelCount);
    var levelIndexEnd = Ktx2Header.StructSize + (long)levelCount * _LEVEL_INDEX_ENTRY_SIZE;
    if (levelIndexEnd > data.Length)
      throw new InvalidDataException("KTX2 level index runs past the end of the file.");

    var dfd = _Section(data, header.DfdByteOffset, header.DfdByteLength, "data format descriptor");
    var kvd = _Section(data, header.KvdByteOffset, header.KvdByteLength, "key/value data");
    var sgd = _Section(data, header.SgdByteOffset, header.SgdByteLength, "supercompression global data");
    if (scheme == Ktx2SupercompressionScheme.BasisLz && sgd.Length == 0)
      throw new InvalidDataException("KTX2 BasisLZ file has no supercompression global data.");

    var keyValues = kvd.Length > 0 ? _ReadKeyValues(data, header.KvdByteOffset, header.KvdByteLength) : [];

    var shape = new KtxFile {
      Version = KtxVersion.Ktx2, Width = header.PixelWidth, Height = header.PixelHeight, Depth = header.PixelDepth,
      Faces = header.FaceCount, ArrayElements = header.LayerCount,
    };

    var mipLevels = new List<KtxMipLevel>(levelCount);
    for (var level = 0; level < levelCount; ++level) {
      var entry = data.AsSpan(Ktx2Header.StructSize + level * _LEVEL_INDEX_ENTRY_SIZE);
      var byteOffset = BinaryPrimitives.ReadInt64LittleEndian(entry);
      var byteLength = BinaryPrimitives.ReadInt64LittleEndian(entry[8..]);
      var uncompressedLength = BinaryPrimitives.ReadInt64LittleEndian(entry[16..]);
      var stored = _Section(data, byteOffset, byteLength, $"level {level}");

      var mipWidth = Math.Max(1, header.PixelWidth >> level);
      var mipHeight = Math.Max(1, header.PixelHeight >> level);
      var images = (long)Ktx2Images.Layers(shape) * Ktx2Images.Faces(shape) * Math.Max(1, header.PixelDepth >> level);

      // Generous: 16 bytes for every texel of the level, with each image rounded up to whole 12x12 blocks.
      var limit = images * (mipWidth + 11) * (mipHeight + 11) * 16;

      byte[] payload;
      switch (scheme) {
        case Ktx2SupercompressionScheme.Zstandard:
        case Ktx2SupercompressionScheme.Zlib:
          if (uncompressedLength <= 0 || uncompressedLength > limit)
            throw new InvalidDataException($"KTX2 level {level} announces {uncompressedLength} uncompressed bytes, which its size does not allow.");
          payload = Ktx2Supercompression.Inflate(scheme, stored, uncompressedLength);
          break;
        default:
          if (stored.Length > limit)
            throw new InvalidDataException($"KTX2 level {level} holds {stored.Length} bytes, more than its size allows.");
          payload = stored.ToArray();
          break;
      }

      mipLevels.Add(new KtxMipLevel { Width = mipWidth, Height = mipHeight, Data = payload });
    }

    var file = new KtxFile {
      Width = header.PixelWidth,
      Height = header.PixelHeight,
      Depth = header.PixelDepth,
      Version = KtxVersion.Ktx2,
      MipmapCount = levelCount,
      Faces = header.FaceCount,
      ArrayElements = header.LayerCount,
      MipLevels = mipLevels,
      KeyValues = keyValues.Count > 0 ? keyValues : null,
      VkFormat = header.VkFormat,
      TypeSize = header.TypeSize,
      SupercompressionScheme = scheme,
      DataFormatDescriptor = dfd.Length > 0 ? dfd.ToArray() : null,
      SupercompressionGlobalData = sgd.Length > 0 ? sgd.ToArray() : null,
    };

    // The global data must describe exactly this file's images.
    if (scheme == Ktx2SupercompressionScheme.BasisLz)
      Ktx2BasisLz.Parse(sgd, Ktx2Images.ImageCount(file));

    return file;
  }

  private static ReadOnlySpan<byte> _Section(byte[] data, long offset, long length, string what) {
    if (length == 0)
      return [];
    if (offset < 0 || length < 0 || offset > data.Length || length > data.Length - offset)
      throw new InvalidDataException($"KTX2 {what} lies outside the file; it is truncated or corrupt.");
    return data.AsSpan((int)offset, (int)length);
  }

  private static List<KtxKeyValue> _ReadKeyValues(byte[] data, ref int offset, int bytesOfKeyValueData, bool isBigEndian) {
    var result = new List<KtxKeyValue>();
    var end = offset + bytesOfKeyValueData;

    while (offset + 4 <= end && offset + 4 <= data.Length) {
      var keyAndValueByteSize = isBigEndian
        ? BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset))
        : BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
      offset += 4;

      if (keyAndValueByteSize <= 0 || offset + keyAndValueByteSize > data.Length)
        break;

      var kvData = data.AsSpan(offset, keyAndValueByteSize);
      var nullIndex = kvData.IndexOf((byte)0);
      if (nullIndex >= 0) {
        var key = Encoding.UTF8.GetString(kvData[..nullIndex]);
        var valueStart = nullIndex + 1;
        var value = valueStart < keyAndValueByteSize ? kvData[valueStart..keyAndValueByteSize].ToArray() : [];
        result.Add(new KtxKeyValue { Key = key, Value = value });
      }

      offset += keyAndValueByteSize;
      // Align to 4 bytes
      offset = (offset + 3) & ~3;
    }

    return result;
  }

  private static List<KtxKeyValue> _ReadKeyValues(byte[] data, int kvdOffset, int kvdLength) {
    var result = new List<KtxKeyValue>();
    var offset = kvdOffset;
    var end = kvdOffset + kvdLength;

    while (offset + 4 <= end && offset + 4 <= data.Length) {
      var keyAndValueByteSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
      offset += 4;

      if (keyAndValueByteSize <= 0 || offset + keyAndValueByteSize > data.Length)
        break;

      var kvData = data.AsSpan(offset, keyAndValueByteSize);
      var nullIndex = kvData.IndexOf((byte)0);
      if (nullIndex >= 0) {
        var key = Encoding.UTF8.GetString(kvData[..nullIndex]);
        var valueStart = nullIndex + 1;
        var value = valueStart < keyAndValueByteSize ? kvData[valueStart..keyAndValueByteSize].ToArray() : [];
        result.Add(new KtxKeyValue { Key = key, Value = value });
      }

      offset += keyAndValueByteSize;
      // Align to 4 bytes
      offset = (offset + 3) & ~3;
    }

    return result;
  }
}
