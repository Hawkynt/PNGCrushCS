using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Txd;

/// <summary>Reads RenderWare texture dictionaries.</summary>
public static class TxdReader {

  /// <summary>Chunk type, size and library stamp.</summary>
  internal const int ChunkHeaderSize = 12;

  /// <summary>Platform, filter/addressing, two 32-byte names: the common head of every native-texture struct.</summary>
  internal const int TextureHeadSize = 72;

  /// <summary>A dictionary rarely holds more than a few thousand textures.</summary>
  internal const int MaxTextures = 65535;

  public static TxdFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TXD file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TxdFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TxdFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TxdFile FromSpan(ReadOnlySpan<byte> data) {
    var (type, size, stamp) = _Header(data, 0);
    if (type != TxdFile.ChunkTextureDictionary)
      throw new InvalidDataException($"Not a texture dictionary: the first chunk is 0x{type:X} instead of 0x16.");

    var end = ChunkHeaderSize + (long)size;
    if (end > data.Length)
      throw new InvalidDataException($"The texture dictionary claims {size} bytes but only {data.Length - ChunkHeaderSize} follow.");

    var body = data[..(int)end];
    var at = ChunkHeaderSize;
    var (structType, structSize, _) = _Header(body, at);
    if (structType != TxdFile.ChunkStruct || structSize < 4 || at + ChunkHeaderSize + structSize > body.Length)
      throw new InvalidDataException("The texture dictionary has no struct chunk.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(body[(at + ChunkHeaderSize)..]);
    var device = BinaryPrimitives.ReadUInt16LittleEndian(body[(at + ChunkHeaderSize + 2)..]);
    at += ChunkHeaderSize + (int)structSize;

    // Each texture needs at least a native chunk, its struct and its extension header.
    if ((long)count * ChunkHeaderSize * 3 > body.Length - at)
      throw new InvalidDataException($"The texture dictionary claims {count} textures, more than its size can hold.");

    var textures = new List<TxdTexture>(count);
    var extension = Array.Empty<byte>();
    while (at + ChunkHeaderSize <= body.Length) {
      var (chunk, chunkSize, _) = _Header(body, at);
      var content = at + ChunkHeaderSize;
      if (content + (long)chunkSize > body.Length)
        throw new InvalidDataException($"Chunk 0x{chunk:X} at offset {at} runs past the dictionary.");

      var span = body.Slice(content, (int)chunkSize);
      if (chunk == TxdFile.ChunkTextureNative && textures.Count < count)
        textures.Add(_ReadNative(span));
      else if (chunk == TxdFile.ChunkExtension)
        extension = span.ToArray();

      at = content + (int)chunkSize;
    }

    if (textures.Count != count)
      throw new InvalidDataException($"The texture dictionary announces {count} textures but holds {textures.Count}.");

    return new() { LibraryStamp = stamp, DeviceId = device, Textures = textures, Extension = extension };
  }

  private static (uint Type, uint Size, uint Stamp) _Header(ReadOnlySpan<byte> data, int at) {
    if (at + ChunkHeaderSize > data.Length)
      throw new InvalidDataException("A RenderWare chunk header is truncated.");

    return (BinaryPrimitives.ReadUInt32LittleEndian(data[at..]),
      BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]),
      BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8)..]));
  }

  /// <summary>A <c>TextureNative</c> chunk: its struct, then its extension.</summary>
  private static TxdTexture _ReadNative(ReadOnlySpan<byte> native) {
    var (type, size, stamp) = _Header(native, 0);
    if (type != TxdFile.ChunkStruct || ChunkHeaderSize + (long)size > native.Length)
      throw new InvalidDataException("A native texture has no struct chunk.");

    var body = native.Slice(ChunkHeaderSize, (int)size);
    var extension = Array.Empty<byte>();
    var next = ChunkHeaderSize + (int)size;
    if (body.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(body) == TxdFile.PlatformPs2FourCc)
      return _ReadPs2(native, body, stamp, next, extension);

    if (next + ChunkHeaderSize <= native.Length) {
      var (extType, extSize, _) = _Header(native, next);
      if (extType == TxdFile.ChunkExtension && next + ChunkHeaderSize + (long)extSize <= native.Length)
        extension = native.Slice(next + ChunkHeaderSize, (int)extSize).ToArray();
    }

    if (body.Length < 4)
      throw new InvalidDataException("A native texture struct is truncated.");

    if (TxdGameCube.IsGameCube(body))
      return _ReadGameCube(body, stamp, extension);

    var platform = BinaryPrimitives.ReadUInt32LittleEndian(body);
    if (platform is TxdFile.PlatformPs2 or not (TxdFile.PlatformD3D8 or TxdFile.PlatformD3D9 or TxdFile.PlatformXbox))
      return new() { Platform = platform, LibraryStamp = stamp, Levels = [body.ToArray()], Extension = extension };

    if (body.Length < TextureHeadSize + 16)
      throw new InvalidDataException("A native texture struct is truncated.");

    var reader = new _Cursor(body, 4);
    var filter = reader.U32();
    var name = reader.Name();
    var mask = reader.Name();
    var format = reader.U32();
    uint alpha;
    ushort cube = 0;
    if (platform == TxdFile.PlatformXbox) {
      alpha = reader.U16();
      cube = reader.U16();
    } else
      alpha = reader.U32();

    int width = reader.U16(), height = reader.U16();
    int depth = reader.U8(), levels = reader.U8(), rasterType = reader.U8();
    var compression = reader.U8();
    var xboxTotal = platform == TxdFile.PlatformXbox ? reader.U32() : 0;
    if (levels == 0)
      throw new InvalidDataException($"Native texture '{name}' has no levels.");

    byte[]? palette = null;
    if ((format & (TxdFile.RasterPal8 | TxdFile.RasterPal4)) != 0) {
      var entries = (format & TxdFile.RasterPal8) != 0 ? 256 : 32;
      palette = reader.Bytes((uint)(entries * 4), "palette");
    }

    List<byte[]> stored = [];
    if (platform == TxdFile.PlatformXbox)
      stored.Add(reader.Bytes(xboxTotal, "texel block"));
    else
      for (var i = 0; i < levels; ++i)
        stored.Add(reader.Bytes(reader.U32(), $"level {i}"));

    return new() {
      Platform = platform, LibraryStamp = stamp, FilterAddressing = filter, Name = name, Mask = mask,
      RasterFormat = format, FormatOrAlpha = alpha, XboxCubeFlag = cube, Width = width, Height = height,
      Depth = depth, LevelCount = levels, RasterType = rasterType, Compression = compression,
      Palette = palette, Levels = stored, Extension = extension,
    };
  }

  /// <summary>
  /// A PS2 native texture (librw <c>ps2::readNativeTexture</c>): an 8-byte struct (FOURCC
  /// <c>PS2\0</c>, filter/addressing), name and mask string chunks, then a struct holding a 64-byte
  /// raster struct and a struct of pixels and palette, then the extension.
  /// </summary>
  private static TxdTexture _ReadPs2(ReadOnlySpan<byte> native, ReadOnlySpan<byte> head, uint stamp, int at, byte[] extension) {
    if (head.Length < 8)
      throw new InvalidDataException("A PS2 native texture struct is truncated.");

    var filter = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
    var name = _String(native, ref at, "name");
    var mask = _String(native, ref at, "mask");
    var (rasterType, rasterSize, _) = _Header(native, at);
    if (rasterType != TxdFile.ChunkStruct || at + ChunkHeaderSize + (long)rasterSize > native.Length)
      throw new InvalidDataException($"PS2 texture '{name}' has no raster struct.");

    var raster = native.Slice(at + ChunkHeaderSize, (int)rasterSize);
    at += ChunkHeaderSize + (int)rasterSize;
    var (extType, extSize, rasterStamp) = _Header(raster, 0);
    if (extType != TxdFile.ChunkStruct || extSize != TxdFile.Ps2RasterHeaderSize || ChunkHeaderSize * 2 + extSize > raster.Length)
      throw new InvalidDataException($"PS2 texture '{name}' has no 64-byte raster header.");

    var header = raster.Slice(ChunkHeaderSize, TxdFile.Ps2RasterHeaderSize);
    var dataAt = ChunkHeaderSize + TxdFile.Ps2RasterHeaderSize;
    var (dataType, dataSize, _) = _Header(raster, dataAt);
    if (dataType != TxdFile.ChunkStruct || dataAt + ChunkHeaderSize + (long)dataSize > raster.Length)
      throw new InvalidDataException($"PS2 texture '{name}' has no pixel struct.");

    if (at + ChunkHeaderSize <= native.Length) {
      var (nextType, nextSize, _) = _Header(native, at);
      if (nextType == TxdFile.ChunkExtension && at + ChunkHeaderSize + (long)nextSize <= native.Length)
        extension = native.Slice(at + ChunkHeaderSize, (int)nextSize).ToArray();
    }

    var width = BinaryPrimitives.ReadInt32LittleEndian(header);
    var height = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
    var depth = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
    var format = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
    if (width is <= 0 or > 65535 || height is <= 0 or > 65535 || depth is <= 0 or > 32)
      throw new InvalidDataException($"PS2 texture '{name}' has an impossible raster of {width}×{height}, depth {depth}.");

    var tex1Low = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
    return new() {
      Platform = TxdFile.PlatformPs2FourCc, LibraryStamp = stamp, FilterAddressing = filter, Name = name, Mask = mask,
      RasterFormat = (uint)(format & 0xFF00), RasterType = format & 0xFF, Width = width, Height = height, Depth = depth,
      LevelCount = (format & TxdFile.RasterMipmap) != 0 ? (int)(tex1Low >> 2) + 1 : 1,
      Ps2RasterHeader = header.ToArray(), Ps2RasterStamp = rasterStamp,
      Levels = [raster.Slice(dataAt + ChunkHeaderSize, (int)dataSize).ToArray()], Extension = extension,
    };
  }

  /// <summary>
  /// A GameCube native texture: its header fields for the model, its struct body kept verbatim
  /// (big-endian, decoded by <see cref="TxdGameCube"/>). Older headers are kept and refused on decode.
  /// </summary>
  private static TxdTexture _ReadGameCube(ReadOnlySpan<byte> body, uint stamp, byte[] extension) {
    var raw = new TxdTexture { Platform = TxdFile.PlatformGameCube, LibraryStamp = stamp, Levels = [body.ToArray()], Extension = extension };
    TxdGameCube.Header header;
    try {
      header = TxdGameCube.ReadHeader(body, stamp);
    } catch (NotSupportedException) {
      return raw;
    }

    return raw with {
      FilterAddressing = header.FilterAddressing, Name = header.Name, Mask = header.Mask, RasterFormat = header.RasterFormat,
      FormatOrAlpha = header.HasAlpha ? 1u : 0u, Width = header.Width, Height = header.Height, Depth = header.Depth,
      LevelCount = header.Levels, Compression = (byte)header.Format,
    };
  }

  /// <summary>A string chunk: zero-terminated ASCII, padded to four bytes.</summary>
  private static string _String(ReadOnlySpan<byte> native, ref int at, string what) {
    var (type, size, _) = _Header(native, at);
    if (type != TxdFile.ChunkString || at + ChunkHeaderSize + (long)size > native.Length)
      throw new InvalidDataException($"A PS2 native texture has no {what} string.");

    var raw = native.Slice(at + ChunkHeaderSize, (int)size);
    at += ChunkHeaderSize + (int)size;
    var end = raw.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
  }

  /// <summary>A bounds-checked little-endian cursor over a native texture struct.</summary>
  private ref struct _Cursor(ReadOnlySpan<byte> data, int at) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at = at;

    public uint U32() {
      this._Need(4);
      var value = BinaryPrimitives.ReadUInt32LittleEndian(this._data[this._at..]);
      this._at += 4;
      return value;
    }

    public ushort U16() {
      this._Need(2);
      var value = BinaryPrimitives.ReadUInt16LittleEndian(this._data[this._at..]);
      this._at += 2;
      return value;
    }

    public byte U8() {
      this._Need(1);
      return this._data[this._at++];
    }

    public string Name() {
      this._Need(32);
      var raw = this._data.Slice(this._at, 32);
      this._at += 32;
      var end = raw.IndexOf((byte)0);
      return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
    }

    public byte[] Bytes(uint count, string what) {
      if (count > this._data.Length - this._at)
        throw new InvalidDataException($"The native texture's {what} claims {count} bytes but only {this._data.Length - this._at} remain.");

      var bytes = this._data.Slice(this._at, (int)count).ToArray();
      this._at += (int)count;
      return bytes;
    }

    private void _Need(int count) {
      if (count > this._data.Length - this._at)
        throw new InvalidDataException("The native texture struct is truncated.");
    }
  }
}
