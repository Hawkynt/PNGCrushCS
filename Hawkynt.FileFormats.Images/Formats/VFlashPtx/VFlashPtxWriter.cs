using System;
using System.Buffers.Binary;

namespace FileFormat.VFlashPtx;

/// <summary>Assembles a V.Flash PTX picture: the 44-byte header, any padding kept from the file read, then the texels.</summary>
public static class VFlashPtxWriter {

  public static byte[] ToBytes(VFlashPtxFile file) {
    if (file.Width is <= 0 or > ushort.MaxValue || file.Height is <= 0 or > ushort.MaxValue)
      throw new ArgumentException($"A PTX picture of {file.Width}x{file.Height} cannot be stored.", nameof(file));

    var texels = file.Texels ?? [];
    if (texels.Length != file.Width * file.Height)
      throw new ArgumentException($"A {file.Width}x{file.Height} PTX picture takes {file.Width * file.Height} texels; {texels.Length} were given.", nameof(file));

    var padding = file.HeaderPadding ?? [];
    var offset = VFlashPtxFile.HeaderSize + padding.Length;
    if (offset > ushort.MaxValue)
      throw new ArgumentException($"A PTX header of {offset} bytes cannot be stored; the offset is a 16-bit word.", nameof(file));

    var result = new byte[offset + texels.Length * 2];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)offset);
    BinaryPrimitives.WriteUInt16LittleEndian(span[6..], file.Field06);
    BinaryPrimitives.WriteUInt16LittleEndian(span[8..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(span[10..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 16);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x20..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x22..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x24..], file.Field24);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x26..], file.Field26);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x28..], file.Field28);
    padding.CopyTo(span[VFlashPtxFile.HeaderSize..]);
    for (var i = 0; i < texels.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(span[(offset + i * 2)..], texels[i]);

    return result;
  }
}
