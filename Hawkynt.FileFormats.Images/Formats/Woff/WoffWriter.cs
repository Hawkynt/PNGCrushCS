using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.TrueType;

namespace FileFormat.Woff;

/// <summary>Packs a font into a WOFF 1.0 file, compressing each table that gets smaller by it.</summary>
public static class WoffWriter {

  public static byte[] ToBytes(WoffFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var font = file.Font.Checked();
    var count = font.Tables.Count;

    using var stream = new MemoryStream();
    stream.SetLength(stream.Position = WoffReader.HeaderSize + count * WoffReader.RecordSize);
    var entries = new (SfntTable Table, int Offset, int Length)[count];
    for (var i = 0; i < count; ++i) {
      var data = font.Tables[i].Data;
      var packed = _Deflate(data);
      entries[i] = (font.Tables[i], (int)stream.Position, _Append(stream, packed.Length < data.Length ? packed : data));
    }

    var metadata = file.Metadata.IsEmpty ? default : _Deflate(file.Metadata);
    var metadataOffset = _Append(stream, metadata) == 0 ? 0 : (int)stream.Position - WoffBlocks.Padded(metadata.Length);

    // The padding of the last block is not there where the file ends with it, unless that is a table.
    if (metadataOffset != 0 && file.PrivateData.IsEmpty)
      stream.SetLength(metadataOffset + metadata.Length);

    var privateOffset = file.PrivateData.IsEmpty ? 0 : (int)stream.Position;
    stream.Write(file.PrivateData.Span);

    var result = stream.ToArray();
    var header = result.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(header, WoffFile.Signature);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], font.Version);
    BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)result.Length);
    BinaryPrimitives.WriteUInt16BigEndian(header[12..], checked((ushort)count));
    BinaryPrimitives.WriteUInt32BigEndian(header[16..], (uint)font.Tables.Aggregate(12 + 16 * count, static (sum, table) => checked(sum + WoffBlocks.Padded(table.Data.Length))));
    BinaryPrimitives.WriteUInt16BigEndian(header[20..], file.MajorVersion);
    BinaryPrimitives.WriteUInt16BigEndian(header[22..], file.MinorVersion);
    BinaryPrimitives.WriteUInt32BigEndian(header[24..], (uint)metadataOffset);
    BinaryPrimitives.WriteUInt32BigEndian(header[28..], (uint)metadata.Length);
    BinaryPrimitives.WriteUInt32BigEndian(header[32..], (uint)file.Metadata.Length);
    BinaryPrimitives.WriteUInt32BigEndian(header[36..], (uint)privateOffset);
    BinaryPrimitives.WriteUInt32BigEndian(header[40..], (uint)file.PrivateData.Length);

    var record = header[WoffReader.HeaderSize..];
    foreach (var (table, offset, length) in entries.OrderBy(static e => e.Table.Tag, StringComparer.Ordinal)) {
      Encoding.Latin1.GetBytes(table.Tag, record);
      BinaryPrimitives.WriteUInt32BigEndian(record[4..], (uint)offset);
      BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)length);
      BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)table.Data.Length);
      BinaryPrimitives.WriteUInt32BigEndian(record[16..], TrueTypeWriter.TableChecksum(table));
      record = record[WoffReader.RecordSize..];
    }

    return result;
  }

  /// <summary>Writes a block and its padding, and gives back its length without.</summary>
  private static int _Append(MemoryStream stream, ReadOnlyMemory<byte> block) {
    stream.Write(block.Span);
    stream.SetLength(stream.Position = WoffBlocks.Padded(checked((int)stream.Position)));
    return block.Length;
  }

  private static ReadOnlyMemory<byte> _Deflate(ReadOnlyMemory<byte> data) {
    using var target = new MemoryStream();
    using (var zlib = new ZLibStream(target, CompressionLevel.SmallestSize, true))
      zlib.Write(data.Span);

    return target.ToArray();
  }
}
