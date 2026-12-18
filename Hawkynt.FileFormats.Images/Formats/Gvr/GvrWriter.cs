using System;
using System.Buffers.Binary;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gvr;

/// <summary>Assembles a GVR texture: the optional GBIX/GCIX chunk, the GVRT header, an internal palette, the levels.</summary>
public static class GvrWriter {

  public static byte[] ToBytes(GvrFile file) {
    if (file.Width is <= 0 or > 0xFFFF || file.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A GVR texture of {file.Width}x{file.Height} cannot be stored.", nameof(file));

    var texture = file.TextureData ?? [];
    var expected = GxTextureCodec.GetDataSize(file.Format, file.Width, file.Height);
    if (texture.Length != expected)
      throw new ArgumentException($"A {file.Width}x{file.Height} texture in {file.Format} takes {expected} bytes; {texture.Length} were given.", nameof(file));

    var palette = file.Flags.HasFlag(GvrFlags.InternalPalette) && GxTextureCodec.PaletteEntries(file.Format) > 0 ? file.PaletteData ?? [] : [];
    var mipMaps = file.Flags.HasFlag(GvrFlags.Mipmaps) ? file.MipMaps ?? [] : [];
    var body = palette.Length + texture.Length;
    foreach (var mip in mipMaps)
      body += mip.Length;

    var gbix = file.GlobalIndexKind == GvrGlobalIndexKind.None ? 0 : 16;
    var result = new byte[gbix + GvrReader.GvrtHeaderSize + body];
    var span = result.AsSpan();
    if (gbix > 0) {
      (file.GlobalIndexKind == GvrGlobalIndexKind.Gbix ? "GBIX"u8 : "GCIX"u8).CopyTo(span);
      BinaryPrimitives.WriteInt32LittleEndian(span[4..], 8);
      BinaryPrimitives.WriteUInt32BigEndian(span[8..], file.GlobalIndex);
    }

    var header = span[gbix..];
    "GVRT"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header[4..], GvrReader.GvrtHeaderSize - 8 + body);
    header[0x0A] = (byte)((byte)file.PaletteFormat << 4 | (byte)file.Flags & 0x0F);
    header[0x0B] = (byte)file.Format;
    BinaryPrimitives.WriteUInt16BigEndian(header[0x0C..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(header[0x0E..], (ushort)file.Height);

    var at = GvrReader.GvrtHeaderSize;
    palette.CopyTo(header[at..]);
    at += palette.Length;
    texture.CopyTo(header[at..]);
    at += texture.Length;
    foreach (var mip in mipMaps) {
      mip.CopyTo(header[at..]);
      at += mip.Length;
    }

    return result;
  }
}
