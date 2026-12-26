using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Txd;

/// <summary>Writes a <see cref="TxdFile"/> back into RenderWare chunks.</summary>
/// <remarks>
/// D3D8, D3D9 and Xbox structs are rebuilt from the model's fields; a PS2 texture is rebuilt as
/// librw's <c>ps2::writeNativeTexture</c> lays it out, from its raster struct and pixel block as read;
/// any other native texture keeps the struct body it was read with. Every chunk carries the dictionary's library stamp except
/// the texture structs, which keep their own.
/// </remarks>
public static class TxdWriter {

  public static byte[] ToBytes(TxdFile file) {
    if (file.Textures.Count > TxdReader.MaxTextures)
      throw new ArgumentException($"A texture dictionary holds at most {TxdReader.MaxTextures} textures.", nameof(file));

    using var body = new MemoryStream();
    var count = new byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(count, (ushort)file.Textures.Count);
    BinaryPrimitives.WriteUInt16LittleEndian(count.AsSpan(2), file.DeviceId);
    _Chunk(body, TxdFile.ChunkStruct, file.LibraryStamp, count);

    foreach (var texture in file.Textures) {
      using var native = new MemoryStream();
      if (texture.Platform == TxdFile.PlatformPs2FourCc)
        _Ps2(native, texture);
      else
        _Chunk(native, TxdFile.ChunkStruct, texture.LibraryStamp, _Struct(texture));

      _Chunk(native, TxdFile.ChunkExtension, file.LibraryStamp, texture.Extension);
      _Chunk(body, TxdFile.ChunkTextureNative, file.LibraryStamp, native.ToArray());
    }

    _Chunk(body, TxdFile.ChunkExtension, file.LibraryStamp, file.Extension);

    using var output = new MemoryStream();
    _Chunk(output, TxdFile.ChunkTextureDictionary, file.LibraryStamp, body.ToArray());
    return output.ToArray();
  }

  private static byte[] _Struct(TxdTexture texture) {
    if (texture.Platform is not (TxdFile.PlatformD3D8 or TxdFile.PlatformD3D9 or TxdFile.PlatformXbox))
      return texture.Levels.Count > 0 ? texture.Levels[0] : [];

    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write(texture.Platform);
    writer.Write(texture.FilterAddressing);
    writer.Write(_Name(texture.Name));
    writer.Write(_Name(texture.Mask));
    writer.Write(texture.RasterFormat);
    if (texture.Platform == TxdFile.PlatformXbox) {
      writer.Write((ushort)texture.FormatOrAlpha);
      writer.Write(texture.XboxCubeFlag);
    } else
      writer.Write(texture.FormatOrAlpha);

    writer.Write(checked((ushort)texture.Width));
    writer.Write(checked((ushort)texture.Height));
    writer.Write(checked((byte)texture.Depth));
    writer.Write(checked((byte)texture.LevelCount));
    writer.Write(checked((byte)texture.RasterType));
    writer.Write(texture.Compression);
    if (texture.Platform == TxdFile.PlatformXbox)
      writer.Write(texture.Levels.Count > 0 ? texture.Levels[0].Length : 0);

    if (texture.Palette != null)
      writer.Write(texture.Palette);

    if (texture.Platform == TxdFile.PlatformXbox) {
      if (texture.Levels.Count > 0)
        writer.Write(texture.Levels[0]);
    } else {
      if (texture.Levels.Count != texture.LevelCount)
        throw new ArgumentException($"Texture '{texture.Name}' announces {texture.LevelCount} levels but holds {texture.Levels.Count}.");

      foreach (var level in texture.Levels) {
        writer.Write(level.Length);
        writer.Write(level);
      }
    }

    writer.Flush();
    return stream.ToArray();
  }

  /// <summary>The PS2 struct (FOURCC, filter/addressing), the name and mask strings, then the raster struct and pixel block in one struct.</summary>
  private static void _Ps2(Stream native, TxdTexture texture) {
    if (texture.Ps2RasterHeader is not { Length: TxdFile.Ps2RasterHeaderSize } header || texture.Levels.Count != 1)
      throw new ArgumentException($"PS2 texture '{texture.Name}' needs its 64-byte raster struct and one pixel block.");

    var head = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(head, TxdFile.PlatformPs2FourCc);
    BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), texture.FilterAddressing);
    _Chunk(native, TxdFile.ChunkStruct, texture.LibraryStamp, head);
    _Chunk(native, TxdFile.ChunkString, texture.LibraryStamp, _String(texture.Name));
    _Chunk(native, TxdFile.ChunkString, texture.LibraryStamp, _String(texture.Mask));

    using var raster = new MemoryStream();
    _Chunk(raster, TxdFile.ChunkStruct, texture.Ps2RasterStamp, header);
    _Chunk(raster, TxdFile.ChunkStruct, texture.Ps2RasterStamp, texture.Levels[0]);
    _Chunk(native, TxdFile.ChunkStruct, texture.Ps2RasterStamp, raster.ToArray());
  }

  /// <summary>A string chunk: ASCII, zero-terminated, padded with zeros to four bytes.</summary>
  private static byte[] _String(string text) {
    var bytes = Encoding.ASCII.GetBytes(text);
    var field = new byte[(bytes.Length + 4) & ~3];
    bytes.CopyTo(field, 0);
    return field;
  }

  /// <summary>A name field: 32 bytes of ASCII, zero-padded, always terminated.</summary>
  private static byte[] _Name(string name) {
    var field = new byte[32];
    var bytes = Encoding.ASCII.GetBytes(name);
    bytes.AsSpan(0, Math.Min(bytes.Length, 31)).CopyTo(field);
    return field;
  }

  private static void _Chunk(Stream stream, uint type, uint stamp, ReadOnlySpan<byte> content) {
    Span<byte> header = stackalloc byte[TxdReader.ChunkHeaderSize];
    BinaryPrimitives.WriteUInt32LittleEndian(header, type);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)content.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], stamp);
    stream.Write(header);
    stream.Write(content);
  }
}
