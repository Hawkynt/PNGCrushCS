using System;
using System.Buffers.Binary;

namespace FileFormat.Gxt;

/// <summary>Assembles GXT file bytes from a <see cref="GxtFile"/>.</summary>
/// <remarks>
/// Always writes header version 3.01, the layout the SDK header documents: header, one
/// texture-info record per texture, the kept extra bytes, the texture data in order and finally
/// the P4 and then the P8 palettes, which close the data region as readers expect.
/// </remarks>
public static class GxtWriter {

  public static byte[] ToBytes(GxtFile file) {
    var textures = file.Textures ?? throw new ArgumentException("A GXT file needs at least one texture.", nameof(file));
    if (textures.Count == 0)
      throw new ArgumentException("A GXT file needs at least one texture.", nameof(file));

    var p4 = file.P4Palettes ?? [];
    var p8 = file.P8Palettes ?? [];
    var extra = file.Extra ?? [];
    foreach (var palette in p4)
      if (palette.Length != GxtReader.P4PaletteSize)
        throw new ArgumentException($"A GXT P4 palette is {GxtReader.P4PaletteSize} bytes, not {palette.Length}.", nameof(file));
    foreach (var palette in p8)
      if (palette.Length != GxtReader.P8PaletteSize)
        throw new ArgumentException($"A GXT P8 palette is {GxtReader.P8PaletteSize} bytes, not {palette.Length}.", nameof(file));

    var dataOffset = GxtReader.HeaderSize + textures.Count * GxtReader.TextureInfoSize + extra.Length;
    long dataSize = (long)p4.Count * GxtReader.P4PaletteSize + (long)p8.Count * GxtReader.P8PaletteSize;
    foreach (var texture in textures)
      dataSize += texture.Data.Length;

    var result = new byte[checked(dataOffset + (int)dataSize)];
    var span = result.AsSpan();
    "GXT\0"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], GxtFile.Version301);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)textures.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)dataOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)dataSize);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)p4.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)p8.Count);

    var at = dataOffset;
    for (var i = 0; i < textures.Count; ++i) {
      var texture = textures[i];
      if (texture.Width is <= 0 or > ushort.MaxValue || texture.Height is <= 0 or > ushort.MaxValue)
        throw new ArgumentException($"GXT texture {i} is {texture.Width}×{texture.Height}; each side must be 1 to {ushort.MaxValue}.", nameof(file));

      var record = span.Slice(GxtReader.HeaderSize + i * GxtReader.TextureInfoSize, GxtReader.TextureInfoSize);
      BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)at);
      BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)texture.Data.Length);
      BinaryPrimitives.WriteInt32LittleEndian(record[8..], texture.PaletteIndex);
      BinaryPrimitives.WriteUInt32LittleEndian(record[12..], texture.Flags);
      BinaryPrimitives.WriteUInt32LittleEndian(record[16..], texture.Type);
      BinaryPrimitives.WriteUInt32LittleEndian(record[20..], texture.Format);
      BinaryPrimitives.WriteUInt16LittleEndian(record[24..], (ushort)texture.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(record[26..], (ushort)texture.Height);
      record[28] = (byte)Math.Clamp(texture.MipCount, 1, 255);

      texture.Data.CopyTo(span[at..]);
      at += texture.Data.Length;
    }

    extra.CopyTo(span[(GxtReader.HeaderSize + textures.Count * GxtReader.TextureInfoSize)..]);
    foreach (var palette in p4) {
      palette.CopyTo(span[at..]);
      at += palette.Length;
    }
    foreach (var palette in p8) {
      palette.CopyTo(span[at..]);
      at += palette.Length;
    }

    return result;
  }
}
