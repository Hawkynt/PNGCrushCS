using System;
using System.Buffers.Binary;

namespace FileFormat.PvrLegacy;

/// <summary>Assembles a legacy PVR texture: the version 1 or 2 header, then the stored surfaces.</summary>
public static class PvrLegacyWriter {

  public static byte[] ToBytes(PvrLegacyFile file) {
    if (file.Version is not (1 or 2))
      throw new ArgumentException($"Legacy PVR version {file.Version} does not exist; it is 1 or 2.", nameof(file));

    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentException($"A legacy PVR of {file.Width}x{file.Height} cannot be stored.", nameof(file));

    if (file.Version == 1 && file.NumSurfaces > 1)
      throw new ArgumentException("A version 1 header has no surface count, so it holds one surface.", nameof(file));

    var data = file.Data ?? [];
    var surface = 0L;
    if (PvrLegacyCodec.IsSupported(file.PixelType)) {
      surface = file.SurfaceSize;
      if (data.Length != surface * file.SurfaceCount)
        throw new ArgumentException($"The {file.SurfaceCount} surfaces of a {file.Width}x{file.Height} {file.PixelType} texture with {file.LevelCount} levels take {surface * file.SurfaceCount} bytes; {data.Length} were given.", nameof(file));
    }

    var headerSize = file.Version == 2 ? PvrLegacyFile.HeaderSizeV2 : PvrLegacyFile.HeaderSizeV1;
    var result = new byte[headerSize + data.Length];
    var span = result.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(span, headerSize);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], file.Height);
    BinaryPrimitives.WriteInt32LittleEndian(span[8..], file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(span[12..], file.MipMapCount);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (file.Flags & ~0xFFu) | (byte)file.PixelType);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)(surface > 0 ? surface : data.Length));
    BinaryPrimitives.WriteInt32LittleEndian(span[24..], file.BitCount);
    BinaryPrimitives.WriteUInt32LittleEndian(span[28..], file.RedMask);
    BinaryPrimitives.WriteUInt32LittleEndian(span[32..], file.GreenMask);
    BinaryPrimitives.WriteUInt32LittleEndian(span[36..], file.BlueMask);
    BinaryPrimitives.WriteUInt32LittleEndian(span[40..], file.AlphaMask);
    if (file.Version == 2) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[44..], PvrLegacyFile.IdentifierV2);
      BinaryPrimitives.WriteInt32LittleEndian(span[48..], file.NumSurfaces);
    }

    data.CopyTo(span[headerSize..]);
    return result;
  }
}
