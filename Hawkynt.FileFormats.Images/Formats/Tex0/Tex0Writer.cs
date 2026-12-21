using System;
using System.Buffers.Binary;
using System.Text;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tex0;

/// <summary>
/// Assembles a TEX0 subfile as Wiimm's tools export one: the 0x40-byte header, every level, then
/// the name as a BRRES string-pool record (length, characters, nought, padded to four bytes).
/// </summary>
public static class Tex0Writer {

  public static byte[] ToBytes(Tex0File file) {
    if (file.Version is not (1 or 3))
      throw new ArgumentException($"TEX0 version {file.Version} is not written; versions 1 and 3 share this layout.", nameof(file));

    if (file.Width is <= 0 or > Tex0Reader.MaxDimension || file.Height is <= 0 or > Tex0Reader.MaxDimension)
      throw new ArgumentException($"A TEX0 texture of {file.Width}x{file.Height} cannot be stored; sides run from 1 to {Tex0Reader.MaxDimension}.", nameof(file));

    if (!GxTextureCodec.IsKnown(file.Format))
      throw new ArgumentException($"GX texture format 0x{(byte)file.Format:X2} is not known.", nameof(file));

    var mipMaps = file.MipMaps ?? [];
    var levels = 1 + mipMaps.Length;
    if (levels > GxTextureCodec.FullChainLevels(file.Width, file.Height))
      throw new ArgumentException($"A {file.Width}x{file.Height} texture cannot have {levels} levels.", nameof(file));

    var texels = 0L;
    for (var level = 0; level < levels; ++level) {
      var given = level == 0 ? file.TextureData ?? [] : mipMaps[level - 1] ?? [];
      var expected = GxTextureCodec.GetLevelSize(file.Format, file.Width, file.Height, level);
      if (given.Length != expected)
        throw new ArgumentException($"Level {level} of a {file.Width}x{file.Height} texture in {file.Format} takes {expected} bytes; {given.Length} were given.", nameof(file));

      texels += expected;
    }

    // The counts must name exactly the levels written, or the reader would find another number.
    var imageCount = file.ImageCount;
    var maxLod = file.MaxLod;
    if (Math.Min(imageCount, float.IsFinite(maxLod) ? Math.Ceiling(Math.Clamp(maxLod + 1.0, 1.0, 64.0)) : 1.0) != levels) {
      imageCount = (uint)levels;
      maxLod = levels - 1;
    }

    var name = file.Name ?? string.Empty;
    var size = checked((int)(Tex0File.HeaderSize + texels));
    var result = new byte[size + NameRecordSize(name)];
    var span = result.AsSpan();
    "TEX0"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)size);
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], file.Version);
    BinaryPrimitives.WriteInt32BigEndian(span[0x0C..], file.BrresOffset);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x10..], Tex0File.HeaderSize);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x14..], (uint)size + 4);
    var indexed = GxTextureCodec.PaletteEntries(file.Format) > 0;
    BinaryPrimitives.WriteUInt32BigEndian(span[0x18..], indexed ? file.Flags | Tex0File.IndexedFlag : file.Flags & ~Tex0File.IndexedFlag);
    BinaryPrimitives.WriteUInt16BigEndian(span[0x1C..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(span[0x1E..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x20..], (uint)file.Format);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x24..], imageCount);
    BinaryPrimitives.WriteSingleBigEndian(span[0x28..], file.MinLod);
    BinaryPrimitives.WriteSingleBigEndian(span[0x2C..], maxLod);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x30..], file.PathOffset);

    var at = Tex0File.HeaderSize;
    (file.TextureData ?? []).CopyTo(span[at..]);
    at += (file.TextureData ?? []).Length;
    foreach (var mip in mipMaps) {
      mip.CopyTo(span[at..]);
      at += mip.Length;
    }

    WriteNameRecord(span[size..], name);
    return result;
  }

  /// <summary>Bytes a name takes in a BRRES string pool: its length word, its characters and a nought, padded to four.</summary>
  internal static int NameRecordSize(string name) => (4 + Encoding.ASCII.GetByteCount(name) + 1 + 3) & ~3;

  internal static void WriteNameRecord(Span<byte> target, string name) {
    var count = Encoding.ASCII.GetBytes(name, target[4..]);
    BinaryPrimitives.WriteUInt32BigEndian(target, (uint)count);
  }
}
