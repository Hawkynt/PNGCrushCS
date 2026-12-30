using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.TrueType;

namespace FileFormat.Woff;

/// <summary>Reads a WOFF 1.0 file and unpacks the font in it.</summary>
/// <remarks>
/// Sizes and places have to be right, as the recommendation demands. What it also has browsers refuse but which takes
/// nothing from the font is let through: a wrong total size, bytes between or after the blocks, and a wrong checksum.
/// </remarks>
public static class WoffReader {

  internal const int HeaderSize = 44, RecordSize = 20;

  public static WoffFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WOFF font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static WoffFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static WoffFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static WoffFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32BigEndian(data) != WoffFile.Signature)
      throw new InvalidDataException("A WOFF file opens with wOFF and a header of 44 bytes, which this does not.");

    var file = new ReadOnlyMemory<byte>(data.ToArray());
    var length = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (length > (uint)data.Length)
      throw new InvalidDataException($"The WOFF file is cut off: it states {length} bytes and has {data.Length}.");

    var count = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
    if (count is 0 or > SfntFont.MaxTables)
      throw new InvalidDataException($"A font of {count} tables is not one this reads.");
    if (HeaderSize + count * RecordSize > data.Length)
      throw new InvalidDataException($"A directory of {count} tables runs past the end of a file of {data.Length} bytes.");

    var tables = new (uint Offset, SfntTable Table)[count];
    for (var i = 0; i < count; ++i) {
      var record = data[(HeaderSize + i * RecordSize)..];
      var tag = Encoding.Latin1.GetString(record[..4]);
      var offset = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
      var packed = WoffBlocks.Part(file, offset, BinaryPrimitives.ReadUInt32BigEndian(record[8..]), tag + " table");
      tables[i] = (offset, new(tag, _Table(packed, BinaryPrimitives.ReadUInt32BigEndian(record[12..]), tag)));
    }

    return new() {
      Font = new SfntFont {
        Version = BinaryPrimitives.ReadUInt32BigEndian(data[4..]),
        // The tables lie in the order they had in the font, which the directory does not say.
        Tables = [.. tables.OrderBy(static t => t.Offset).Select(static t => t.Table)],
      }.Checked(),
      MajorVersion = BinaryPrimitives.ReadUInt16BigEndian(data[20..]),
      MinorVersion = BinaryPrimitives.ReadUInt16BigEndian(data[22..]),
      Metadata = _Metadata(
        WoffBlocks.Part(file, BinaryPrimitives.ReadUInt32BigEndian(data[24..]), BinaryPrimitives.ReadUInt32BigEndian(data[28..]), "metadata"),
        BinaryPrimitives.ReadUInt32BigEndian(data[32..])
      ),
      PrivateData = WoffBlocks.Part(file, BinaryPrimitives.ReadUInt32BigEndian(data[36..]), BinaryPrimitives.ReadUInt32BigEndian(data[40..]), "private data"),
    };
  }

  /// <summary>A table is stored where its two sizes are the same, and compressed where the packed one is smaller.</summary>
  private static ReadOnlyMemory<byte> _Table(ReadOnlyMemory<byte> packed, uint length, string tag) {
    if (packed.Length == length)
      return packed;
    if (packed.Length > length)
      throw new InvalidDataException($"The {tag} table takes {packed.Length} bytes compressed and {length} without, which the format does not allow.");

    return _Inflate(packed, length, tag + " table");
  }

  /// <summary>The metadata, or nothing where it is damaged: a reader has to treat such a file as one without.</summary>
  private static ReadOnlyMemory<byte> _Metadata(ReadOnlyMemory<byte> packed, uint length) {
    if (packed.IsEmpty)
      return default;

    try {
      return _Inflate(packed, length, "metadata");
    } catch (InvalidDataException) {
      return default;
    }
  }

  private static byte[] _Inflate(ReadOnlyMemory<byte> packed, uint length, string what) {
    using var source = new MemoryStream(packed.ToArray(), false);
    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
    return WoffBlocks.Unpack(zlib, length, what);
  }
}
