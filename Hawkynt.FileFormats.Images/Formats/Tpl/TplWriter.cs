using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tpl;

/// <summary>
/// Assembles a TPL file the way Wiimm's tools lay one out: the header (and a TPLx extended header),
/// the image table, then for each picture its palette header and palette, its image header and,
/// aligned to 32 bytes, its levels.
/// </summary>
public static class TplWriter {

  public static byte[] ToBytes(TplFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var images = file.Images ?? [];
    if (images.Count == 0)
      throw new ArgumentException("A TPL file holds at least one picture.", nameof(file));

    var table = file.Extension == null ? TplFile.HeaderSize : TplFile.ExtendedHeaderSize;
    using var stream = new MemoryStream();
    var head = new byte[table + images.Count * 8];
    BinaryPrimitives.WriteUInt32BigEndian(head, TplFile.Magic);
    BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), (uint)images.Count);
    BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), (uint)table);
    if (file.Extension is { } x) {
      BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(0x0C), TplFile.ExtensionMagic);
      BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(0x10), x.Width);
      BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(0x14), x.Height);
      BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(0x18), x.Icons);
    }

    stream.Write(head);
    for (var i = 0; i < images.Count; ++i) {
      var image = images[i] ?? throw new ArgumentException($"Picture {i} is missing.", nameof(file));
      _Validate(image, i);
      var entry = head.AsSpan(table + i * 8);
      if (image.PaletteData is { } palette) {
        BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)stream.Position);
        var paletteHeader = new byte[TplFile.PaletteHeaderSize];
        BinaryPrimitives.WriteUInt16BigEndian(paletteHeader, (ushort)(palette.Length / 2));
        paletteHeader[2] = image.PaletteUnpacked;
        paletteHeader[3] = image.PalettePadding;
        BinaryPrimitives.WriteUInt32BigEndian(paletteHeader.AsSpan(4), (uint)image.PaletteFormat);
        BinaryPrimitives.WriteUInt32BigEndian(paletteHeader.AsSpan(8), (uint)stream.Position + TplFile.PaletteHeaderSize);
        stream.Write(paletteHeader);
        stream.Write(palette);
        // The image header that follows is aligned to four bytes, as wimgt writes it.
        while (stream.Position % 4 != 0)
          stream.WriteByte(0);
      }

      BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)stream.Position);
      var imageHeader = new byte[TplFile.ImageHeaderSize];
      var dataOffset = (stream.Position + TplFile.ImageHeaderSize + 31) & ~31L;
      BinaryPrimitives.WriteUInt16BigEndian(imageHeader, (ushort)image.Height);
      BinaryPrimitives.WriteUInt16BigEndian(imageHeader.AsSpan(2), (ushort)image.Width);
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(4), (uint)image.Format);
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(8), checked((uint)dataOffset));
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(0x0C), image.WrapS);
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(0x10), image.WrapT);
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(0x14), image.MinFilter);
      BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(0x18), image.MagFilter);
      BinaryPrimitives.WriteSingleBigEndian(imageHeader.AsSpan(0x1C), image.LodBias);
      imageHeader[0x20] = image.EdgeLod;
      imageHeader[0x21] = image.MinLod;
      imageHeader[0x22] = _WrittenMaxLod(image);
      imageHeader[0x23] = image.Unpacked;
      stream.Write(imageHeader);
      stream.Write(new byte[dataOffset - stream.Position]);
      stream.Write(image.TextureData);
      foreach (var mip in image.MipMaps ?? [])
        stream.Write(mip);
    }

    var result = stream.ToArray();
    head.CopyTo(result, 0);
    return result;
  }

  /// <summary>
  /// The largest LOD as stored: the picture's own when it names exactly the levels given (a value
  /// past the end of the chain included), otherwise the number of smaller levels, so that the
  /// reader finds every level and no bytes of the next picture.
  /// </summary>
  private static byte _WrittenMaxLod(TplImage image) {
    var given = (image.MipMaps ?? []).Length;
    var named = Math.Min(image.MaxLod, GxTextureCodec.FullChainLevels(image.Width, image.Height) - 1);
    return named == given ? image.MaxLod : (byte)given;
  }

  private static void _Validate(TplImage image, int index) {
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"TPL picture {index} of {image.Width}x{image.Height} cannot be stored.");

    if (!GxTextureCodec.IsKnown(image.Format))
      throw new ArgumentException($"GX texture format 0x{(byte)image.Format:X2} of picture {index} is not known.");

    var mipMaps = image.MipMaps ?? [];
    if (mipMaps.Length >= GxTextureCodec.FullChainLevels(image.Width, image.Height) || mipMaps.Length > 0xFF)
      throw new ArgumentException($"TPL picture {index} of {image.Width}x{image.Height} cannot have {mipMaps.Length} smaller levels.");

    for (var level = 0; level <= mipMaps.Length; ++level) {
      var given = level == 0 ? image.TextureData ?? [] : mipMaps[level - 1] ?? [];
      var expected = GxTextureCodec.GetLevelSize(image.Format, image.Width, image.Height, level);
      if (given.Length != expected)
        throw new ArgumentException($"Level {level} of TPL picture {index}, {image.Width}x{image.Height} in {image.Format}, takes {expected} bytes; {given.Length} were given.");
    }

    if (image.PaletteData is { } palette && (palette.Length % 2 != 0 || palette.Length / 2 > 0xFFFF))
      throw new ArgumentException($"The palette of picture {index} is not a whole number of at most 65535 two-byte entries.");
  }
}
