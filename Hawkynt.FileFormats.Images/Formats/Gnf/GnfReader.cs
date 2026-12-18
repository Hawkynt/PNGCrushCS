using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Gnf;

/// <summary>Reads PS4 GNF texture files from bytes, streams, or file paths.</summary>
/// <remarks>
/// Header: <c>GNF </c>, the byte count of the rest of the header, version, texture count,
/// log2 data alignment, a pad byte and the size of the whole file; then one 32-byte descriptor per
/// texture and user data up to the end of the header. Texture data follows the header; each
/// descriptor's base address gives its offset there in 256-byte units and its last word its size.
/// </remarks>
public static class GnfReader {

  internal const int FixedHeaderSize = 16;
  internal const int DescriptorSize = 32;

  public static GnfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GNF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GnfFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GnfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GnfFile FromSpan(ReadOnlySpan<byte> data) {
    var (count, headerEnd) = _Header(data);

    var textures = new List<GnfTexture>(count);
    for (var i = 0; i < count; ++i) {
      var descriptor = _Descriptor(data, i);
      var texture = new GnfTexture { Descriptor = descriptor };
      var offset = headerEnd + texture.DataOffset;
      var size = (long)texture.StoredSize;
      if (offset > data.Length)
        throw new InvalidDataException($"GNF texture {i} starts past the end of the file.");

      // A size word of zero, or one running past the file, means the data runs to the end.
      if (size == 0 || offset + size > data.Length)
        size = data.Length - offset;
      textures.Add(texture with { Data = data.Slice((int)offset, (int)size).ToArray() });
    }

    var userStart = FixedHeaderSize + count * DescriptorSize;
    return new() {
      Version = data[8], Alignment = data[10], Textures = textures,
      UserData = data[userStart..headerEnd].ToArray(),
    };
  }

  /// <summary>Reads the header and the first descriptor without touching texture data.</summary>
  internal static bool TryReadFirstDescriptor(ReadOnlySpan<byte> data, out int count, out GnfTexture first) {
    count = 0;
    first = new();
    if (data.Length < FixedHeaderSize + DescriptorSize || !data.StartsWith("GNF "u8))
      return false;

    count = data[9];
    if (count == 0)
      return false;

    first = new() { Descriptor = _Descriptor(data, 0) };
    return true;
  }

  private static (int Count, int HeaderEnd) _Header(ReadOnlySpan<byte> data) {
    if (data.Length < FixedHeaderSize + DescriptorSize)
      throw new InvalidDataException("Data too small for a GNF file.");
    if (!data.StartsWith("GNF "u8))
      throw new InvalidDataException("Not a GNF file: the signature is not 'GNF '.");

    var contents = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var count = data[9];
    if (count == 0)
      throw new InvalidDataException("The GNF header names no texture.");

    var descriptorsEnd = FixedHeaderSize + count * DescriptorSize;
    if (contents > (uint)(data.Length - 8) || 8 + contents < descriptorsEnd)
      throw new InvalidDataException($"The GNF header claims {contents} header bytes for {count} descriptors in a {data.Length}-byte file.");

    return (count, 8 + (int)contents);
  }

  private static uint[] _Descriptor(ReadOnlySpan<byte> data, int index) {
    var words = new uint[8];
    var at = FixedHeaderSize + index * DescriptorSize;
    for (var w = 0; w < 8; ++w)
      words[w] = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4 * w)..]);
    return words;
  }
}
