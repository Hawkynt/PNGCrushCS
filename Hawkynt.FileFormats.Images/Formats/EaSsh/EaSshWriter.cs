using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.EaSsh;

/// <summary>Writes EA PS2 shape archives, every image uncompressed, each record padded to 16 bytes.</summary>
public static class EaSshWriter {

  private const int _FILE_HEADER_SIZE = 16;
  private const int _DIRECTORY_ENTRY_SIZE = 8;
  private const int _RECORD_HEADER_SIZE = 16;

  public static byte[] ToBytes(EaSshFile file) {
    var entries = file.Entries ?? throw new InvalidDataException("An SSH archive needs entries.");
    if (entries.Count == 0)
      throw new InvalidDataException("An SSH archive needs at least one entry.");

    using var body = new MemoryStream();
    var offsets = new int[entries.Count];
    var directoryEnd = _Align(_FILE_HEADER_SIZE + entries.Count * _DIRECTORY_ENTRY_SIZE);
    for (var i = 0; i < entries.Count; ++i) {
      var entry = entries[i];
      offsets[i] = directoryEnd + (int)body.Length;
      var dataLength = _Align(_RECORD_HEADER_SIZE + entry.Data.Length);
      var record = new byte[dataLength];
      record[0] = (byte)(entry.Type & 0x7F);
      _WriteLink(record, entry.Attachments.Count > 0 ? dataLength : 0);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)entry.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), (ushort)entry.Height);
      BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(8), entry.CenterX);
      BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(10), entry.CenterY);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(12), entry.ShapeX);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(14), entry.ShapeY);
      entry.Data.CopyTo(record.AsSpan(_RECORD_HEADER_SIZE));
      body.Write(record);
      for (var a = 0; a < entry.Attachments.Count; ++a) {
        var attachment = entry.Attachments[a];
        var length = _Align(4 + attachment.Body.Length);
        var bytes = new byte[length];
        bytes[0] = attachment.Id;
        _WriteLink(bytes, a + 1 < entry.Attachments.Count ? length : 0);
        attachment.Body.CopyTo(bytes.AsSpan(4));
        body.Write(bytes);
      }
    }

    var result = new byte[directoryEnd + body.Length];
    "SHPS"u8.CopyTo(result);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), entries.Count);
    Encoding.ASCII.GetBytes((file.Version ?? "G354").PadRight(4)[..4]).CopyTo(result, 12);
    for (var i = 0; i < entries.Count; ++i) {
      var at = _FILE_HEADER_SIZE + i * _DIRECTORY_ENTRY_SIZE;
      Encoding.ASCII.GetBytes((entries[i].Tag ?? "img0").PadRight(4)[..4]).CopyTo(result, at);
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at + 4), offsets[i]);
    }

    body.ToArray().CopyTo(result, directoryEnd);
    return result;
  }

  private static int _Align(int value) => (value + 15) & ~15;

  private static void _WriteLink(Span<byte> record, int link) {
    if (link > 0xFFFFFF)
      throw new InvalidDataException("An SSH record is too large for its 24-bit link.");

    record[1] = (byte)link;
    record[2] = (byte)(link >> 8);
    record[3] = (byte)(link >> 16);
  }
}
