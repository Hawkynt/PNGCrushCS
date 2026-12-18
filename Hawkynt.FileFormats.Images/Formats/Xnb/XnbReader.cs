using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Xnb;

/// <summary>Reads XNB files whose primary asset is a Texture2D, Texture3D or TextureCube.</summary>
public static class XnbReader {

  /// <summary>Magic, platform, version, flags and the 32-bit file size.</summary>
  internal const int HeaderSize = 10;

  /// <summary>An XNB file names a handful of readers; hundreds mean garbage.</summary>
  internal const int MaxTypeReaders = 256;

  /// <summary>Longest type-reader name accepted (assembly-qualified generic names run to a few hundred bytes).</summary>
  internal const int MaxNameLength = 4096;

  /// <summary>A mip chain of a 2^31 texture has 32 levels.</summary>
  internal const int MaxMips = 32;

  /// <summary>LZX expands a 32 KiB frame from a few bytes at most this much; LZ4 cannot exceed 255:1.</summary>
  internal const int MaxLzxRatio = 2048;
  internal const int MaxLz4Ratio = 255;

  public static XnbFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("XNB file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static XnbFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static XnbFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static XnbFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith("XNB"u8))
      throw new InvalidDataException("Not an XNB file: the file does not start with \"XNB\".");

    var platform = (char)data[3];
    var version = data[4];
    var flags = data[5];
    if (version == 4)
      throw new NotSupportedException("XNA Game Studio 3.x XNB files (version 4) are not read; only version 5 is.");
    if (version != 5)
      throw new InvalidDataException($"XNB version {version} is not known.");

    var fileSize = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);
    if (fileSize < HeaderSize || fileSize > data.Length)
      throw new InvalidDataException($"The XNB header claims {fileSize} bytes but the file holds {data.Length}.");

    data = data[..(int)fileSize];
    byte[] payload;
    if ((flags & (XnbFile.FlagLzx | XnbFile.FlagLz4)) != 0) {
      if (data.Length < HeaderSize + 4)
        throw new InvalidDataException("The compressed XNB header is truncated.");

      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[HeaderSize..]);
      var packed = data[(HeaderSize + 4)..];
      var lz4 = (flags & XnbFile.FlagLz4) != 0;
      if (size > (long)packed.Length * (lz4 ? MaxLz4Ratio : MaxLzxRatio) + 64 || size > Array.MaxLength)
        throw new InvalidDataException($"{packed.Length} compressed XNB bytes cannot expand to {size}.");

      payload = lz4 ? Lz4Block.Unpack(packed, (int)size) : XnbLzx.Decompress(packed, (int)size);
    } else
      payload = data[HeaderSize..].ToArray();

    return _ReadContent(payload) with { Platform = platform, Version = version, Flags = flags };
  }

  private static XnbFile _ReadContent(byte[] payload) {
    var reader = new _Cursor(payload);
    var readerCount = reader.Read7BitInt();
    if (readerCount is 0 or > MaxTypeReaders)
      throw new InvalidDataException($"An XNB file with {readerCount} type readers is not plausible.");

    var readers = new XnbTypeReader[readerCount];
    for (var i = 0; i < readerCount; ++i)
      readers[i] = new(reader.ReadString(), reader.ReadInt32());

    var shared = reader.Read7BitInt();
    var typeId = reader.Read7BitInt();
    if (typeId == 0)
      throw new InvalidDataException("The XNB primary asset is null.");
    if (typeId > readerCount)
      throw new InvalidDataException($"The XNB primary asset names type reader {typeId} of {readerCount}.");

    var name = readers[typeId - 1].Name;
    var bare = name.Split(',')[0].Trim();
    var kind = bare switch {
      "Microsoft.Xna.Framework.Content.Texture2DReader" => XnbTextureKind.Texture2D,
      "Microsoft.Xna.Framework.Content.Texture3DReader" => XnbTextureKind.Texture3D,
      "Microsoft.Xna.Framework.Content.TextureCubeReader" => XnbTextureKind.TextureCube,
      _ => throw new NotSupportedException($"The XNB asset is read by '{bare}', not by a texture reader; only Texture2D, Texture3D and TextureCube assets are images."),
    };

    var format = (XnbSurfaceFormat)reader.ReadInt32();
    if (!XnbSurfaceFormats.IsKnown(format))
      throw new InvalidDataException($"XNB surface format {(int)format} does not exist.");

    int width, height, depth = 1;
    if (kind == XnbTextureKind.TextureCube)
      width = height = reader.ReadDimension();
    else {
      width = reader.ReadDimension();
      height = reader.ReadDimension();
      if (kind == XnbTextureKind.Texture3D)
        depth = reader.ReadDimension();
    }

    var mips = reader.ReadInt32();
    if (mips is <= 0 or > MaxMips)
      throw new InvalidDataException($"An XNB texture cannot have {mips} mip levels.");

    var levelCount = kind == XnbTextureKind.TextureCube ? 6 * mips : mips;
    var levels = new List<byte[]>(levelCount);
    for (var i = 0; i < levelCount; ++i)
      levels.Add(reader.ReadBlock());

    return new() {
      TypeReaders = readers, TypeId = typeId, SharedResourceCount = shared,
      Kind = kind, SurfaceFormat = format, Width = width, Height = height, Depth = depth, MipCount = mips,
      Levels = levels, Trailer = reader.Rest(),
    };
  }

  /// <summary>A bounds-checked little-endian cursor over the decompressed content.</summary>
  private sealed class _Cursor(byte[] data) {
    private int _at;

    public int Read7BitInt() {
      var result = 0;
      for (var shift = 0; shift < 35; shift += 7) {
        var value = this._Byte();
        result |= (value & 0x7F) << shift;
        if ((value & 0x80) == 0)
          return result < 0 ? throw new InvalidDataException("An XNB 7-bit encoded integer is negative.") : result;
      }

      throw new InvalidDataException("An XNB 7-bit encoded integer runs past five bytes.");
    }

    public int ReadInt32() {
      this._Need(4);
      var value = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(this._at));
      this._at += 4;
      return value;
    }

    public int ReadDimension() {
      var value = this.ReadInt32();
      return value is > 0 and <= 65536 ? value : throw new InvalidDataException($"An XNB texture dimension of {(uint)value} is not plausible.");
    }

    public string ReadString() {
      var length = this.Read7BitInt();
      if (length > MaxNameLength)
        throw new InvalidDataException($"An XNB type-reader name of {length} bytes is not plausible.");

      this._Need(length);
      var text = Encoding.UTF8.GetString(data, this._at, length);
      this._at += length;
      return text;
    }

    public byte[] ReadBlock() {
      var size = (uint)this.ReadInt32();
      if (size > data.Length - this._at)
        throw new InvalidDataException($"An XNB mip level claims {size} bytes but only {data.Length - this._at} remain.");

      var block = data.AsSpan(this._at, (int)size).ToArray();
      this._at += (int)size;
      return block;
    }

    public byte[] Rest() => data.AsSpan(this._at).ToArray();

    private byte _Byte() {
      this._Need(1);
      return data[this._at++];
    }

    private void _Need(int count) {
      if (count > data.Length - this._at)
        throw new InvalidDataException("The XNB content is truncated.");
    }
  }
}
