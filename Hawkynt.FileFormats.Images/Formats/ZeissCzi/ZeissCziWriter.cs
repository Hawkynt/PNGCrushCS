using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.ZeissCzi;

/// <summary>Writes CZI files laid out as libCZI does: file header, sub-blocks, metadata, directory; segments 32-byte aligned.</summary>
public static class ZeissCziWriter {

  /// <summary>libCZI pads every segment's data to a multiple of 32 bytes.</summary>
  private const int _ALIGNMENT = 32;

  /// <summary>The file header segment's allocated size.</summary>
  private const int _FILE_HEADER_SIZE = 512;

  public static byte[] ToBytes(ZeissCziFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.SubBlocks.Count == 0)
      throw new ArgumentException("CZI file needs at least one sub-block.", nameof(file));

    using var output = new MemoryStream();
    output.Write(new byte[_SegmentStart(_FILE_HEADER_SIZE)]);

    var positions = new long[file.SubBlocks.Count];
    for (var i = 0; i < file.SubBlocks.Count; ++i) {
      positions[i] = output.Position;
      _SubBlock(output, file.SubBlocks[i]);
    }

    var metadataPosition = output.Position;
    var xml = Encoding.UTF8.GetBytes(file.Metadata.Length > 0 ? file.Metadata : _Metadata(file));
    var metadata = new byte[256 + xml.Length];
    BinaryPrimitives.WriteInt32LittleEndian(metadata, xml.Length);
    xml.CopyTo(metadata, 256);
    _Segment(output, ZeissCziReader.MetadataId, metadata);

    var directoryPosition = output.Position;
    using (var directory = new MemoryStream()) {
      var head = new byte[128];
      BinaryPrimitives.WriteInt32LittleEndian(head, file.SubBlocks.Count);
      directory.Write(head);
      for (var i = 0; i < file.SubBlocks.Count; ++i)
        directory.Write(_Entry(file.SubBlocks[i], positions[i]));
      _Segment(output, ZeissCziReader.DirectoryId, directory.ToArray());
    }

    // The file header: version 1.0, a fresh GUID as primary and file id, part 0, and the positions.
    var bytes = output.ToArray();
    var header = new byte[_FILE_HEADER_SIZE];
    BinaryPrimitives.WriteInt32LittleEndian(header, 1);
    var guid = Guid.NewGuid().ToByteArray();
    guid.CopyTo(header, 16);
    guid.CopyTo(header, 32);
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(52), directoryPosition);
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(60), metadataPosition);
    _WriteHeader(bytes, 0, "ZISRAWFILE", _FILE_HEADER_SIZE, _FILE_HEADER_SIZE);
    header.CopyTo(bytes, ZeissCziReader.SegmentHeaderSize);
    return bytes;
  }

  private static int _SegmentStart(int allocated) => ZeissCziReader.SegmentHeaderSize + allocated;

  private static byte[] _Entry(ZeissCziSubBlock block, long position) {
    var entry = new byte[32 + block.Dimensions.Count * 20];
    entry[0] = (byte)'D';
    entry[1] = (byte)'V';
    BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(2), block.PixelType);
    BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(6), position);
    BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(18), block.Compression);
    entry[22] = (byte)block.PyramidType;
    BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(28), block.Dimensions.Count);
    for (var i = 0; i < block.Dimensions.Count; ++i) {
      var dimension = block.Dimensions[i];
      var at = 32 + i * 20;
      Encoding.ASCII.GetBytes(dimension.Dimension).AsSpan(0, Math.Min(4, dimension.Dimension.Length)).CopyTo(entry.AsSpan(at));
      BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(at + 4), dimension.Start);
      BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(at + 8), dimension.Size);
      BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(at + 16), dimension.StoredSize);
    }

    return entry;
  }

  private static void _SubBlock(MemoryStream output, ZeissCziSubBlock block) {
    var entry = _Entry(block, output.Position);
    var metadata = Encoding.UTF8.GetBytes(block.Metadata);
    var data = new byte[16 + Math.Max(240, entry.Length) + metadata.Length + block.Data.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data, metadata.Length);
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), block.Data.Length);
    entry.CopyTo(data, 16);
    var at = 16 + Math.Max(240, entry.Length);
    metadata.CopyTo(data, at);
    block.Data.CopyTo(data, at + metadata.Length);
    _Segment(output, ZeissCziReader.SubBlockId, data);
  }

  /// <summary>A segment: id, allocated size (data padded to 32 bytes), used size, data, padding.</summary>
  private static void _Segment(MemoryStream output, string id, byte[] data) {
    var allocated = (data.Length + _ALIGNMENT - 1) / _ALIGNMENT * _ALIGNMENT;
    var header = new byte[ZeissCziReader.SegmentHeaderSize];
    _WriteHeader(header, 0, id, allocated, data.Length);
    output.Write(header);
    output.Write(data);
    output.Write(new byte[allocated - data.Length]);
  }

  private static void _WriteHeader(byte[] target, int at, string id, long allocated, long used) {
    Encoding.ASCII.GetBytes(id).CopyTo(target, at);
    BinaryPrimitives.WriteInt64LittleEndian(target.AsSpan(at + 16), allocated);
    BinaryPrimitives.WriteInt64LittleEndian(target.AsSpan(at + 24), used);
  }

  /// <summary>The minimal ImageDocument libCZI writes: sizes per dimension and the pixel type.</summary>
  private static string _Metadata(ZeissCziFile file) {
    var block = file.SubBlocks[0];
    var sizes = new StringBuilder();
    foreach (var name in new[] { "X", "Y", "Z", "C", "T", "S", "M" }) {
      var extent = name is "X" or "Y"
        ? file.SubBlocks.Max(b => (long)(b.Dimension(name)?.Start ?? 0) + (b.Dimension(name)?.Size ?? 1)) - file.SubBlocks.Min(b => (long)(b.Dimension(name)?.Start ?? 0))
        : file.SubBlocks.Select(b => b.Dimension(name)?.Start ?? 0).Distinct().Count();
      sizes.Append(CultureInfo.InvariantCulture, $"<Size{name}>{extent}</Size{name}>");
    }

    var type = ZeissCziSubBlock.NameOf(block.PixelType);
    return $"<ImageDocument><Metadata><Information><Image>{sizes}<Dimensions><Channels><Channel Id=\"Channel:0\"><PixelType>{type}</PixelType></Channel></Channels></Dimensions><PixelType>{type}</PixelType></Image><Application><Name>Hawkynt.FileFormats.Images</Name></Application></Information></Metadata></ImageDocument>";
  }
}
