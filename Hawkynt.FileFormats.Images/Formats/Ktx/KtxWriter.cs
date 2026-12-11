using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Ktx;

/// <summary>Assembles KTX file bytes from a KtxFile model.</summary>
public static class KtxWriter {

  public static byte[] ToBytes(KtxFile file) {
    ArgumentNullException.ThrowIfNull(file);

    return file.Version == KtxVersion.Ktx2 ? _WriteKtx2(file) : _WriteKtx1(file);
  }

  private static byte[] _WriteKtx1(KtxFile file) {
    using var ms = new MemoryStream();

    // Build key-value data
    var kvBytes = _BuildKeyValueData(file, bigEndian: false);

    var header = new KtxHeader(
      KtxHeader.EndiannessLE,
      file.GlType,
      file.GlTypeSize,
      file.GlFormat,
      file.GlInternalFormat,
      file.GlBaseInternalFormat,
      file.Width,
      file.Height,
      file.Depth,
      file.ArrayElements,
      file.Faces,
      file.MipmapCount,
      kvBytes.Length
    );

    var headerBytes = new byte[KtxHeader.StructSize];
    header.WriteTo(headerBytes);
    KtxHeader.Identifier.AsSpan().CopyTo(headerBytes);
    ms.Write(headerBytes);

    // Write key-value data
    if (kvBytes.Length > 0)
      ms.Write(kvBytes);

    // Write mip levels
    foreach (var mip in file.MipLevels) {
      var sizeBytes = new byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(sizeBytes, mip.Data.Length);
      ms.Write(sizeBytes);
      ms.Write(mip.Data);

      // Align to 4 bytes
      var padding = (4 - (int)(ms.Position % 4)) % 4;
      for (var i = 0; i < padding; ++i)
        ms.WriteByte(0);
    }

    return ms.ToArray();
  }

  // KTX2 layout per the specification: header, level index, DFD, key/value data, supercompression global
  // data (8-byte aligned), then the levels from the smallest up, each aligned to lcm(texel block size, 4)
  // unless supercompressed. Zstandard and zlib levels are packed here; BasisLZ levels arrive packed.
  private static byte[] _WriteKtx2(KtxFile file) {
    var scheme = file.SupercompressionScheme;
    if (scheme is < Ktx2SupercompressionScheme.None or > Ktx2SupercompressionScheme.Zlib)
      throw new NotSupportedException($"KTX2 supercompression scheme {scheme} cannot be written (0 none, 1 BasisLZ, 2 Zstandard and 3 zlib can).");
    if (scheme == Ktx2SupercompressionScheme.BasisLz && file.SupercompressionGlobalData is not { Length: > 0 })
      throw new InvalidOperationException("A BasisLZ KTX2 file needs its supercompression global data.");

    var levelCount = Math.Max(1, file.MipmapCount);
    var levelIndexSize = levelCount * 24;

    var dfdBytes = file.DataFormatDescriptor is { Length: > 0 } dfd ? dfd : _DefaultDfd(file);
    var kvBytes = _BuildKeyValueData(file, bigEndian: false, sorted: true);
    var sgdBytes = scheme == Ktx2SupercompressionScheme.BasisLz ? file.SupercompressionGlobalData! : [];

    var stored = new byte[levelCount][];
    var uncompressed = new long[levelCount];
    for (var i = 0; i < levelCount; ++i) {
      var raw = i < file.MipLevels.Count ? file.MipLevels[i].Data : [];
      stored[i] = scheme is Ktx2SupercompressionScheme.Zstandard or Ktx2SupercompressionScheme.Zlib
        ? Ktx2Supercompression.Deflate(scheme, raw)
        : raw;
      uncompressed[i] = scheme == Ktx2SupercompressionScheme.BasisLz ? 0 : raw.Length;
    }

    var dfdOffset = Ktx2Header.StructSize + levelIndexSize;
    var kvdOffset = dfdOffset + dfdBytes.Length;
    long position = kvdOffset + kvBytes.Length;
    long sgdOffset = 0;
    if (sgdBytes.Length > 0) {
      sgdOffset = (position + 7) & ~7L;
      position = sgdOffset + sgdBytes.Length;
    }

    var alignment = scheme == Ktx2SupercompressionScheme.None ? _Lcm(_TexelBlockBytes(file, dfdBytes), 4) : 1;
    var levelOffsets = new long[levelCount];
    for (var i = levelCount - 1; i >= 0; --i) {
      position = (position + alignment - 1) / alignment * alignment;
      levelOffsets[i] = position;
      position += stored[i].Length;
    }

    var header = new Ktx2Header(
      file.VkFormat,
      file.TypeSize,
      file.Width,
      file.Height,
      file.Depth,
      file.ArrayElements,
      file.Faces,
      file.MipmapCount,
      scheme,
      dfdOffset,
      dfdBytes.Length,
      kvBytes.Length > 0 ? kvdOffset : 0,
      kvBytes.Length,
      sgdOffset,
      sgdBytes.Length
    );

    var output = new byte[position];
    header.WriteTo(output);
    Ktx2Header.Identifier.AsSpan().CopyTo(output);

    for (var i = 0; i < levelCount; ++i) {
      var entry = output.AsSpan(Ktx2Header.StructSize + i * 24);
      BinaryPrimitives.WriteInt64LittleEndian(entry, levelOffsets[i]);
      BinaryPrimitives.WriteInt64LittleEndian(entry[8..], stored[i].Length);
      BinaryPrimitives.WriteInt64LittleEndian(entry[16..], uncompressed[i]);
      stored[i].CopyTo(output.AsSpan((int)levelOffsets[i]));
    }

    dfdBytes.CopyTo(output.AsSpan(dfdOffset));
    kvBytes.CopyTo(output.AsSpan(kvdOffset));
    sgdBytes.CopyTo(output.AsSpan((int)sgdOffset));
    return output;
  }

  // A descriptor for the formats this library writes itself; anything else gets an empty (size-only) one.
  private static byte[] _DefaultDfd(KtxFile file) {
    var descriptor = file.VkFormat switch {
      37 => Ktx2DataFormatDescriptor.ForUnorm8(4, srgb: false),
      43 => Ktx2DataFormatDescriptor.ForUnorm8(4, srgb: true),
      23 => Ktx2DataFormatDescriptor.ForUnorm8(3, srgb: false),
      29 => Ktx2DataFormatDescriptor.ForUnorm8(3, srgb: true),
      Ktx2Images.VkUndefined when file.SupercompressionScheme == Ktx2SupercompressionScheme.BasisLz
        => Ktx2DataFormatDescriptor.ForEtc1s(_BasisLzHasAlpha(file), srgb: true),
      Ktx2Images.VkUndefined => Ktx2DataFormatDescriptor.ForUastc(hasAlpha: true, srgb: true),
      _ => null,
    };

    return descriptor?.ToBytes() ?? [4, 0, 0, 0];
  }

  private static bool _BasisLzHasAlpha(KtxFile file) {
    var global = Ktx2BasisLz.Parse(file.SupercompressionGlobalData!, Ktx2Images.ImageCount(file));
    return global.Images.Length > 0 && global.Images[0].AlphaLength > 0;
  }

  // Bytes per texel block, for level alignment: from the descriptor when it has one, else from the VkFormat.
  private static int _TexelBlockBytes(KtxFile file, byte[] dfd) {
    if (dfd.Length > 4)
      try {
        var parsed = Ktx2DataFormatDescriptor.Parse(dfd);
        if (parsed.BytesPlane[0] > 0)
          return parsed.BytesPlane[0];
      } catch (InvalidDataException) {
      }

    return file.VkFormat switch {
      23 or 29 => 3,
      >= 131 and <= 134 or 139 or 140 or >= 149 and <= 152 or 155 or 156 => 8,
      >= 135 and <= 184 or Ktx2Images.VkUndefined => 16,
      >= Ktx2Images.VkAstc4x4Sfloat and <= Ktx2Images.VkAstc4x4Sfloat + 13 => 16,
      _ => 4,
    };
  }

  private static int _Lcm(int a, int b) {
    int x = a, y = b;
    while (y != 0)
      (x, y) = (y, x % y);
    return a / x * b;
  }

  private static byte[] _BuildKeyValueData(KtxFile file, bool bigEndian, bool sorted = false) {
    if (file.KeyValues == null || file.KeyValues.Count == 0)
      return [];

    using var ms = new MemoryStream();
    // KTX2 requires the entries sorted by key, compared as raw UTF-8 bytes.
    var entries = sorted
      ? file.KeyValues.OrderBy(static kv => kv.Key, StringComparer.Ordinal).ToList()
      : file.KeyValues;
    foreach (var kv in entries) {
      var keyBytes = Encoding.UTF8.GetBytes(kv.Key);
      var keyAndValueByteSize = keyBytes.Length + 1 + kv.Value.Length; // key + NUL + value

      var sizeBytes = new byte[4];
      if (bigEndian)
        BinaryPrimitives.WriteInt32BigEndian(sizeBytes, keyAndValueByteSize);
      else
        BinaryPrimitives.WriteInt32LittleEndian(sizeBytes, keyAndValueByteSize);

      ms.Write(sizeBytes);
      ms.Write(keyBytes);
      ms.WriteByte(0); // NUL separator
      ms.Write(kv.Value);

      // Align to 4 bytes
      var padding = (4 - (int)(ms.Position % 4)) % 4;
      for (var i = 0; i < padding; ++i)
        ms.WriteByte(0);
    }

    return ms.ToArray();
  }
}
