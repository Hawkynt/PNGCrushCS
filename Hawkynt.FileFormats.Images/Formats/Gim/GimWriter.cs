using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Codecs.ConsoleTextures;

namespace FileFormat.Gim;

/// <summary>Assembles GIM file bytes from a <see cref="GimFile"/>.</summary>
/// <remarks>
/// The chunk tree is the one PuyoTools writes: a root chunk holding one picture chunk per picture
/// (image block, then palette block when there is one) and a file-info chunk when any of its
/// strings is set. Every block carries one level and one frame.
/// </remarks>
public static class GimWriter {

  public static byte[] ToBytes(GimFile file) {
    if (file.Pictures is not { Count: > 0 })
      throw new ArgumentException("A GIM file needs at least one picture.", nameof(file));

    var bigEndian = file.BigEndian;
    var pictures = new List<byte[]>();
    foreach (var picture in file.Pictures)
      pictures.Add(_Picture(picture, bigEndian));

    var info = _Info(file, bigEndian);
    var contentSize = info.Length;
    foreach (var picture in pictures)
      contentSize += picture.Length;

    using var stream = new MemoryStream(GimReader.SignatureSize + GimReader.ChunkHeaderSize + contentSize);
    stream.Write(bigEndian ? ".GIM1.00\0PS3"u8 : "MIG.00.1PSP\0"u8);
    stream.Write(stackalloc byte[4]);
    _ChunkHeader(stream, GimReader.RootChunk, GimReader.ChunkHeaderSize + contentSize, GimReader.ChunkHeaderSize, bigEndian);
    foreach (var picture in pictures)
      stream.Write(picture);
    stream.Write(info);
    return stream.ToArray();
  }

  private static byte[] _Picture(GimPicture picture, bool bigEndian) {
    if (!GimPicture.IsKnown(picture.PixelFormat))
      throw new NotSupportedException($"GIM pixel format 0x{(ushort)picture.PixelFormat:X4} cannot be written.");
    if (picture.Width is <= 0 or > ushort.MaxValue || picture.Height is <= 0 or > ushort.MaxValue)
      throw new ArgumentException($"A GIM picture is 1 to {ushort.MaxValue} pixels on a side, not {picture.Width}×{picture.Height}.");
    if (picture.Swizzled && (picture.Stride % TextureSwizzle.PspBlockStride != 0 || picture.StoredRows % TextureSwizzle.PspBlockRows != 0))
      throw new ArgumentException("A swizzled GIM picture needs a pitch alignment of 16 bytes and a height alignment of 8 rows.");

    var rows = GimPicture.IsDxt(picture.PixelFormat) ? GimPicture.RoundUp(picture.StoredRows, 4) : picture.StoredRows;
    var pixelBytes = picture.Stride * rows;
    if (picture.PixelData.Length < pixelBytes)
      throw new ArgumentException($"The GIM picture needs {pixelBytes} bytes of stored pixels but holds {picture.PixelData.Length}.");

    var hasPalette = GimPicture.IsIndexed(picture.PixelFormat) && picture.Palette.Length > 0;
    var image = _Block(GimReader.ImageChunk, picture.PixelFormat, picture.Swizzled, picture.Width, picture.Height,
      hasPalette ? picture.BitsPerPixel : 32, picture.PitchAlignment, picture.HeightAlignment,
      picture.PixelData.AsSpan(0, pixelBytes), bigEndian);

    byte[] palette = [];
    if (hasPalette) {
      var entrySize = GimPicture.BitsOf(picture.PaletteFormat) / 8;
      var entries = picture.Palette.Length / entrySize;
      palette = _Block(GimReader.PaletteChunk, picture.PaletteFormat, false, entries, 1, 32, 16, 1,
        picture.Palette.AsSpan(0, entries * entrySize), bigEndian);
    }

    using var stream = new MemoryStream();
    _ChunkHeader(stream, GimReader.PictureChunk, GimReader.ChunkHeaderSize + image.Length + palette.Length, GimReader.ChunkHeaderSize, bigEndian);
    stream.Write(image);
    stream.Write(palette);
    return stream.ToArray();
  }

  /// <summary>An image or palette block: chunk header, the 0x40-byte block header with its one-entry offset table, then the data.</summary>
  private static byte[] _Block(ushort type, GimPixelFormat format, bool swizzled, int width, int height, int bpp,
    int pitchAlign, int heightAlign, ReadOnlySpan<byte> data, bool bigEndian) {
    var size = GimReader.ChunkHeaderSize + GimReader.BlockHeaderSize + data.Length;
    var block = new byte[size];
    var span = block.AsSpan();
    _ChunkHeader(span, type, size, size, bigEndian);

    var h = span[GimReader.ChunkHeaderSize..];
    _U16(h, 0x00, 0x30, bigEndian);
    _U16(h, 0x04, (ushort)format, bigEndian);
    _U16(h, 0x06, (ushort)(swizzled ? 1 : 0), bigEndian);
    _U16(h, 0x08, (ushort)width, bigEndian);
    _U16(h, 0x0A, (ushort)height, bigEndian);
    _U16(h, 0x0C, (ushort)bpp, bigEndian);
    _U16(h, 0x0E, (ushort)pitchAlign, bigEndian);
    _U16(h, 0x10, (ushort)heightAlign, bigEndian);
    _U16(h, 0x12, 2, bigEndian);
    _U32(h, 0x18, 0x30, bigEndian);
    _U32(h, 0x1C, GimReader.BlockHeaderSize, bigEndian);
    _U32(h, 0x20, (uint)(GimReader.BlockHeaderSize + data.Length), bigEndian);
    _U16(h, 0x28, (ushort)(type == GimReader.ImageChunk ? 1 : 2), bigEndian);
    _U16(h, 0x2A, 1, bigEndian);
    _U16(h, 0x2C, 3, bigEndian);
    _U16(h, 0x2E, 1, bigEndian);
    _U32(h, 0x30, GimReader.BlockHeaderSize, bigEndian);
    data.CopyTo(h[GimReader.BlockHeaderSize..]);
    return block;
  }

  private static byte[] _Info(GimFile file, bool bigEndian) {
    if (file.OriginalName == null && file.User == null && file.Timestamp == null && file.Program == null)
      return [];

    using var strings = new MemoryStream();
    foreach (var text in (ReadOnlySpan<string?>)[file.OriginalName, file.User, file.Timestamp, file.Program]) {
      strings.Write(Encoding.ASCII.GetBytes(text ?? string.Empty));
      strings.WriteByte(0);
    }

    using var stream = new MemoryStream();
    var size = GimReader.ChunkHeaderSize + (int)strings.Length;
    _ChunkHeader(stream, GimReader.FileInfoChunk, size, size, bigEndian);
    strings.WriteTo(stream);
    return stream.ToArray();
  }

  private static void _ChunkHeader(Stream stream, ushort type, int size, int next, bool bigEndian) {
    Span<byte> header = stackalloc byte[GimReader.ChunkHeaderSize];
    header.Clear();
    _ChunkHeader(header, type, size, next, bigEndian);
    stream.Write(header);
  }

  /// <summary>Type, total size, offset of the first child (the size itself for a leaf) and payload offset.</summary>
  private static void _ChunkHeader(Span<byte> header, ushort type, int size, int next, bool bigEndian) {
    _U16(header, 0, type, bigEndian);
    _U32(header, 4, (uint)size, bigEndian);
    _U32(header, 8, (uint)next, bigEndian);
    _U32(header, 12, GimReader.ChunkHeaderSize, bigEndian);
  }

  private static void _U16(Span<byte> target, int at, ushort value, bool bigEndian) {
    if (bigEndian)
      BinaryPrimitives.WriteUInt16BigEndian(target[at..], value);
    else
      BinaryPrimitives.WriteUInt16LittleEndian(target[at..], value);
  }

  private static void _U32(Span<byte> target, int at, uint value, bool bigEndian) {
    if (bigEndian)
      BinaryPrimitives.WriteUInt32BigEndian(target[at..], value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(target[at..], value);
  }
}
