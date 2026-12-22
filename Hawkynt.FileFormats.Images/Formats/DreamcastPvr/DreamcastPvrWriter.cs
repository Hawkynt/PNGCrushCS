using System;
using System.Buffers.Binary;

namespace FileFormat.DreamcastPvr;

/// <summary>Assembles a Dreamcast PVR texture: an optional 16-byte GBIX chunk, the PVRT header and the texture data.</summary>
public static class DreamcastPvrWriter {

  public static byte[] ToBytes(DreamcastPvrFile file) {
    if (file.Width is <= 0 or > 0xFFFF || file.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A Dreamcast PVR of {file.Width}x{file.Height} cannot be stored.", nameof(file));

    var (codebook, mipmaps, main) = DreamcastPvrCodec.Layout(file.DataFormat, file.Width, file.Height);
    var data = file.Data ?? [];
    if (data.Length != codebook + mipmaps + main)
      throw new ArgumentException($"A {file.Width}x{file.Height} Dreamcast PVR ({file.DataFormat}) takes {codebook + mipmaps + main} bytes of texture data; {data.Length} were given.", nameof(file));

    var gbix = file.HasGlobalIndex ? 16 : 0;
    var result = new byte[gbix + DreamcastPvrReader.PvrtHeaderSize + data.Length];
    var span = result.AsSpan();
    if (gbix > 0) {
      "GBIX"u8.CopyTo(span);
      BinaryPrimitives.WriteInt32LittleEndian(span[4..], 8);
      BinaryPrimitives.WriteUInt32LittleEndian(span[8..], file.GlobalIndex);
    }

    var header = span[gbix..];
    "PVRT"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header[4..], DreamcastPvrReader.PvrtHeaderSize - 8 + data.Length);
    header[8] = (byte)file.PixelFormat;
    header[9] = (byte)file.DataFormat;
    BinaryPrimitives.WriteUInt16LittleEndian(header[12..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)file.Height);
    data.CopyTo(header[DreamcastPvrReader.PvrtHeaderSize..]);
    return result;
  }
}
