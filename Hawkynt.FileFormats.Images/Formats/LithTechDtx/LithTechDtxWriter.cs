using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.LithTechDtx;

/// <summary>Writes LithTech DTX textures: the header as the file states it, then the payload unchanged.</summary>
public static class LithTechDtxWriter {

  public static byte[] ToBytes(LithTechDtxFile file) {
    if (file.Extra is not { Length: 12 })
      throw new InvalidDataException("A DTX header carries exactly twelve extra bytes.");

    var commandLength = file.Version == LithTechDtxFile.VersionLithTech1 ? 0 : LithTechDtxFile.CommandStringLength;
    var payload = file.Payload ?? [];
    var layout = LithTechDtxReader.Layout(file.Version, file.PixelFormat, file.Width, file.Height, file.MipMapCount, file.IsCubeMap);
    if (payload.Length < layout.Required)
      throw new InvalidDataException("The DTX payload is shorter than its mip-maps.");

    var result = new byte[LithTechDtxFile.BaseHeaderSize + commandLength + payload.Length];
    var span = result.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], file.Version);
    BinaryPrimitives.WriteUInt16LittleEndian(span[8..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(span[10..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(span[12..], (ushort)file.MipMapCount);
    BinaryPrimitives.WriteUInt16LittleEndian(span[14..], (ushort)file.SectionCount);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], file.Flags);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], file.UserFlags);
    file.Extra.CopyTo(span[24..]);
    (file.CommandString ?? []).AsSpan(0, Math.Min(commandLength, file.CommandString?.Length ?? 0)).CopyTo(span[LithTechDtxFile.BaseHeaderSize..]);
    payload.CopyTo(span[(LithTechDtxFile.BaseHeaderSize + commandLength)..]);
    return result;
  }
}
