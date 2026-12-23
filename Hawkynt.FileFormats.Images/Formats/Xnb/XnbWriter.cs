using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Xnb;

/// <summary>Writes an <see cref="XnbFile"/> as an uncompressed XNA 4.0 XNB file.</summary>
public static class XnbWriter {

  public static byte[] ToBytes(XnbFile file) {
    if (file.TypeReaders is not { Count: > 0 })
      throw new ArgumentException("An XNB file needs at least one type reader.", nameof(file));

    var expected = file.Kind == XnbTextureKind.TextureCube ? 6 * file.MipCount : file.MipCount;
    if (file.Levels.Count != expected)
      throw new ArgumentException($"A {file.Kind} with {file.MipCount} mip levels stores {expected} levels, not {file.Levels.Count}.", nameof(file));

    using var stream = new MemoryStream();
    stream.Write("XNB"u8);
    stream.WriteByte((byte)file.Platform);
    stream.WriteByte(5);
    stream.WriteByte((byte)(file.Flags & XnbFile.FlagHiDef));
    stream.Write(new byte[4]);

    _Write7Bit(stream, file.TypeReaders.Count);
    foreach (var reader in file.TypeReaders) {
      var name = Encoding.UTF8.GetBytes(reader.Name);
      _Write7Bit(stream, name.Length);
      stream.Write(name);
      _WriteInt32(stream, reader.Version);
    }

    _Write7Bit(stream, file.SharedResourceCount);
    _Write7Bit(stream, file.TypeId);
    _WriteInt32(stream, (int)file.SurfaceFormat);
    _WriteInt32(stream, file.Width);
    if (file.Kind != XnbTextureKind.TextureCube)
      _WriteInt32(stream, file.Height);
    if (file.Kind == XnbTextureKind.Texture3D)
      _WriteInt32(stream, file.Depth);

    _WriteInt32(stream, file.MipCount);
    foreach (var level in file.Levels) {
      _WriteInt32(stream, level.Length);
      stream.Write(level);
    }

    stream.Write(file.Trailer);
    var bytes = stream.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), (uint)bytes.Length);
    return bytes;
  }

  private static void _Write7Bit(Stream stream, int value) {
    var v = (uint)value;
    while (v >= 0x80) {
      stream.WriteByte((byte)(v | 0x80));
      v >>= 7;
    }

    stream.WriteByte((byte)v);
  }

  private static void _WriteInt32(Stream stream, int value) {
    Span<byte> word = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(word, value);
    stream.Write(word);
  }
}
