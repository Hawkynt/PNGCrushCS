using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Gtf;

/// <summary>Reads PS3 GTF texture files from bytes, streams, or file paths.</summary>
public static class GtfReader {

  internal const int HeaderSize = 12;
  internal const int AttributeSize = 36;

  /// <summary>The most textures one file holds; GtfDdsSharp refuses more than 255 as well.</summary>
  internal const int MaxTextures = 255;

  public static GtfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GTF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GtfFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GtfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GtfFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize + AttributeSize)
      throw new InvalidDataException("Data too small for a GTF file.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(data);
    var count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (count is 0 or > MaxTextures || HeaderSize + count * AttributeSize > (uint)data.Length)
      throw new InvalidDataException($"The GTF header claims {count} textures, which the file cannot hold.");

    var textures = new List<GtfTexture>((int)count);
    for (var i = 0; i < count; ++i)
      textures.Add(_Attribute(data, HeaderSize + i * AttributeSize, i, copyData: true));

    return new() { Version = version, Textures = textures };
  }

  /// <summary>
  /// Whether <paramref name="data"/> holds a GTF header whose every attribute record is
  /// consistent: a known format byte, a dimension of 1–3, sizes within the RSX's 4096 limit and
  /// texture data inside the file, after the records.
  /// </summary>
  internal static bool LooksLikeGtf(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize + AttributeSize)
      return false;

    var count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (count is 0 or > MaxTextures || HeaderSize + count * AttributeSize > (uint)data.Length)
      return false;

    try {
      for (var i = 0; i < count; ++i)
        _Attribute(data, HeaderSize + i * AttributeSize, i, copyData: false);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static GtfTexture _Attribute(ReadOnlySpan<byte> data, int at, int index, bool copyData) {
    var record = data.Slice(at, AttributeSize);
    var id = BinaryPrimitives.ReadUInt32BigEndian(record);
    var offset = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
    var size = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
    var format = record[12];
    var mipmap = record[13];
    var dimension = record[14];
    var cubemap = record[15];
    var remap = BinaryPrimitives.ReadUInt32BigEndian(record[16..]);
    var width = BinaryPrimitives.ReadUInt16BigEndian(record[20..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(record[22..]);
    var depth = BinaryPrimitives.ReadUInt16BigEndian(record[24..]);
    var location = record[26];
    var pitch = BinaryPrimitives.ReadUInt32BigEndian(record[28..]);
    var gcmOffset = BinaryPrimitives.ReadUInt32BigEndian(record[32..]);

    // The linear (0x20) and unnormalized (0x40) bits aside, every RSX format code is 0x81–0x9F.
    if ((format & 0x9F) is < 0x81 or > 0x9F)
      throw new InvalidDataException($"GTF texture {index} has format byte 0x{format:X2}, which is not an RSX texture format.");
    if (dimension is < 1 or > 3 || cubemap > 1 || mipmap is 0 or > 13)
      throw new InvalidDataException($"GTF texture {index} has an impossible shape (dimension {dimension}, cubemap {cubemap}, {mipmap} levels).");
    if (width is 0 or > 4096 || height is 0 or > 4096 || depth is 0 or > 512)
      throw new InvalidDataException($"GTF texture {index} is {width}×{height}×{depth}, outside the RSX's limits.");

    var recordsEnd = HeaderSize + (long)BinaryPrimitives.ReadUInt32BigEndian(data[8..]) * AttributeSize;
    if (offset < recordsEnd || offset > (uint)data.Length || size > (uint)data.Length - offset)
      throw new InvalidDataException($"GTF texture {index} lies outside the file ({offset} + {size} of {data.Length}).");

    return new() {
      Id = id, Format = format, MipCount = mipmap, Dimension = dimension, Cubemap = cubemap == 1, Remap = remap,
      Width = width, Height = height, Depth = depth, Location = location, Pitch = pitch, GcmOffset = gcmOffset,
      Data = copyData ? data.Slice((int)offset, (int)size).ToArray() : [],
    };
  }
}
