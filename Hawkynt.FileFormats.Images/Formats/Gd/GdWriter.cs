using System;
using System.Buffers.Binary;

namespace FileFormat.Gd;

/// <summary>Assembles <c>.gd</c> bytes in the layout the file names, the way libgd's <c>gdImageGd</c> does for 2.x.</summary>
public static class GdWriter {

  public static byte[] ToBytes(GdFile file) {
    var width = file.Width;
    var height = file.Height;
    if (width is <= 0 or > 0xFFFF || height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A GD image of {width}x{height} cannot be stored.", nameof(file));

    // A GD 1.x width of 65534 or 65535 would read back as a GD 2.x signature.
    if (file.Variant == GdVariant.Gd1Palette && width >= GdReader.TrueColorSignature)
      throw new ArgumentException($"A GD 1.x image cannot be {width} pixels wide: the width would read as a GD 2.x signature.", nameof(file));

    var bytesPerPixel = file.IsTrueColor ? 4 : 1;
    var pixelBytes = width * height * bytesPerPixel;
    if (file.PixelData is not { } pixels || pixels.Length != pixelBytes)
      throw new ArgumentException($"A {width}x{height} {file.Variant} GD image takes {pixelBytes} bytes of pixels; {file.PixelData?.Length ?? 0} were given.", nameof(file));

    if (!file.IsTrueColor && (file.Palette is not { Length: GdFile.PaletteEntries * 4 } || file.ColorsTotal is < 0 or > GdFile.PaletteEntries))
      throw new ArgumentException("A GD palette image needs 256 RGBA palette entries and a colour count of at most 256.", nameof(file));

    var headerSize = file.Variant switch {
      GdVariant.Gd1Palette => 7 + GdFile.PaletteEntries * 3,
      GdVariant.Gd2Palette => 13 + GdFile.PaletteEntries * 4,
      _ => 11,
    };

    var result = new byte[headerSize + pixelBytes];
    var span = result.AsSpan();
    switch (file.Variant) {
      case GdVariant.Gd1Palette:
        BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)height);
        span[4] = (byte)Math.Min(file.ColorsTotal, 255);
        BinaryPrimitives.WriteUInt16BigEndian(span[5..], (ushort)(file.Transparent is >= 0 and <= 0xFFFF ? file.Transparent : GdReader.Gd1NoTransparency));
        for (var i = 0; i < GdFile.PaletteEntries; ++i)
          file.Palette.AsSpan(i * 4, 3).CopyTo(span[(7 + i * 3)..]);
        break;
      case GdVariant.Gd2Palette:
        BinaryPrimitives.WriteUInt16BigEndian(span, GdReader.PaletteSignature);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)height);
        span[6] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(span[7..], (ushort)file.ColorsTotal);
        BinaryPrimitives.WriteInt32BigEndian(span[9..], file.Transparent);
        file.Palette.CopyTo(span[13..]);
        break;
      default:
        BinaryPrimitives.WriteUInt16BigEndian(span, GdReader.TrueColorSignature);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)height);
        span[6] = 1;
        BinaryPrimitives.WriteInt32BigEndian(span[7..], file.Transparent);
        break;
    }

    pixels.CopyTo(span[headerSize..]);
    return result;
  }
}
