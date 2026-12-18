using System;
using System.Buffers.Binary;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Bti;

/// <summary>Assembles a BTI texture: the header, every level from offset 0x20, then the palette.</summary>
public static class BtiWriter {

  public static byte[] ToBytes(BtiFile file) {
    if (file.Width is <= 0 or > BtiFile.MaxDimension || file.Height is <= 0 or > BtiFile.MaxDimension)
      throw new ArgumentException($"A BTI texture of {file.Width}x{file.Height} cannot be stored; sides run from 1 to {BtiFile.MaxDimension}.", nameof(file));

    if (!GxTextureCodec.IsKnown(file.Format))
      throw new ArgumentException($"GX texture format 0x{(byte)file.Format:X2} is not known.", nameof(file));

    var mipMaps = file.MipMaps ?? [];
    var levels = 1 + mipMaps.Length;
    if (levels > Math.Min(0xFF, GxTextureCodec.FullChainLevels(file.Width, file.Height)))
      throw new ArgumentException($"A {file.Width}x{file.Height} texture cannot have {levels} levels.", nameof(file));

    var texture = file.TextureData ?? [];
    var images = 0L;
    for (var level = 0; level < levels; ++level) {
      var given = level == 0 ? texture : mipMaps[level - 1] ?? [];
      var expected = GxTextureCodec.GetLevelSize(file.Format, file.Width, file.Height, level);
      if (given.Length != expected)
        throw new ArgumentException($"Level {level} of a {file.Width}x{file.Height} texture in {file.Format} takes {expected} bytes; {given.Length} were given.", nameof(file));

      images += expected;
    }

    var palette = file.PaletteData ?? [];
    if (palette.Length % 2 != 0 || palette.Length / 2 > 0xFFFF)
      throw new ArgumentException($"A palette of {palette.Length} bytes is not a whole number of at most 65535 two-byte entries.", nameof(file));

    var result = new byte[checked(BtiFile.HeaderSize + images + palette.Length)];
    var span = result.AsSpan();
    span[0] = (byte)file.Format;
    span[1] = file.AlphaSetting;
    BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)file.Height);
    span[6] = file.WrapS;
    span[7] = file.WrapT;
    span[8] = file.PalettesEnabled;
    span[9] = (byte)file.PaletteFormat;
    BinaryPrimitives.WriteUInt16BigEndian(span[0x0A..], (ushort)(palette.Length / 2));
    BinaryPrimitives.WriteUInt32BigEndian(span[0x0C..], palette.Length > 0 ? (uint)(BtiFile.HeaderSize + images) : 0u);
    (file.Reserved ?? []).AsSpan(0, Math.Min(3, (file.Reserved ?? []).Length)).CopyTo(span[0x10..]);
    span[0x13] = file.MaxAnisotropy;
    span[0x14] = file.MinFilter;
    span[0x15] = file.MagFilter;
    span[0x16] = (byte)file.MinLod;
    span[0x17] = (byte)file.MaxLod;
    span[0x18] = (byte)levels;
    span[0x19] = file.Unknown19;
    BinaryPrimitives.WriteInt16BigEndian(span[0x1A..], file.LodBias);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x1C..], BtiFile.HeaderSize);

    var at = BtiFile.HeaderSize;
    texture.CopyTo(span[at..]);
    at += texture.Length;
    foreach (var mip in mipMaps) {
      mip.CopyTo(span[at..]);
      at += mip.Length;
    }

    palette.CopyTo(span[at..]);
    return result;
  }
}
