using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Source2Texture;

/// <summary>Reads Source 2 compiled textures (<c>.vtex_c</c>): the resource block table and the VTEX header.</summary>
public static class Source2TextureReader {

  /// <summary>The only resource header version ValveResourceFormat accepts (<c>KnownHeaderVersion</c>).</summary>
  internal const ushort ResourceHeaderVersion = 12;

  /// <summary>File size, header version, resource version, block-table offset and block count.</summary>
  internal const int ResourceHeaderSize = 16;

  /// <summary>Version 1 VTEX header: version, flags, reflectivity, size, format, mips, picmip, extra-data list.</summary>
  internal const int TextureHeaderSize = 40;

  /// <summary>Legacy (resource version 0) header: size, format, mips, picmip, multisample, flags, reflectivity.</summary>
  internal const int LegacyHeaderSize = 32;

  /// <summary>Block tables are short; a resource with more blocks than this is taken for garbage.</summary>
  internal const int MaxBlocks = 64;

  /// <summary>Extra-data entries are few (fallback bits, sheet, metadata, mip sizes, radiance SH).</summary>
  internal const int MaxExtraData = 32;

  /// <summary>The <c>VTexExtraData</c> values read here.</summary>
  internal const uint ExtraMetadata = 3;
  internal const uint ExtraCompressedMipSize = 4;

  public static Source2TextureFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Source 2 texture file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Source2TextureFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Source2TextureFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes hold a resource header, a block table and a texture header that agree.</summary>
  internal static bool LooksLikeTexture(ReadOnlySpan<byte> data) {
    try {
      _ = _Parse(data, headerOnly: true);
      return true;
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return false;
    }
  }

  public static Source2TextureFile FromSpan(ReadOnlySpan<byte> data) => _Parse(data, headerOnly: false);

  private static Source2TextureFile _Parse(ReadOnlySpan<byte> data, bool headerOnly) {
    if (data.Length < ResourceHeaderSize)
      throw new InvalidDataException("Data too small for a Source 2 resource.");

    var headerVersion = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    if (headerVersion != ResourceHeaderVersion)
      throw new InvalidDataException($"Resource header version {headerVersion} is not {ResourceHeaderVersion}.");

    var resourceVersion = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var tableOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    var blockCount = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    if (blockCount is 0 or > MaxBlocks)
      throw new InvalidDataException($"A resource with {blockCount} blocks is not plausible.");

    var table = 8L + tableOffset;
    if (table < ResourceHeaderSize || table + blockCount * 12 > data.Length)
      throw new InvalidDataException("The resource block table lies outside the file.");

    List<string> types = [];
    int dataOffset = -1, dataSize = 0;
    var hasNtro = false;
    for (var i = 0; i < blockCount; ++i) {
      var entry = (int)table + i * 12;
      var type = data.Slice(entry, 4);
      foreach (var c in type)
        if (c is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9')))
          throw new InvalidDataException("A resource block type is not four letters or digits.");

      var name = $"{(char)type[0]}{(char)type[1]}{(char)type[2]}{(char)type[3]}";
      types.Add(name);
      var offset = entry + 4L + BinaryPrimitives.ReadUInt32LittleEndian(data[(entry + 4)..]);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(entry + 8)..]);
      if (offset + size > data.Length)
        throw new InvalidDataException($"Resource block {name} lies outside the file.");

      hasNtro |= name == "NTRO";
      if (name == "DATA") {
        dataOffset = (int)offset;
        dataSize = (int)size;
      }
    }

    if (dataOffset < 0)
      throw new InvalidDataException("The resource has no DATA block.");

    var block = data.Slice(dataOffset, dataSize);
    var file = resourceVersion == 0
      ? _ReadLegacy(block, hasNtro)
      : _ReadVersion1(block);

    file = file with { ResourceVersion = resourceVersion, BlockTypes = types };
    _CheckFormat(file);
    if (headerOnly)
      return file;

    var texels = data[(dataOffset + dataSize)..];
    file = file with { Data = texels.ToArray() };
    _ = Source2TextureFile.LevelOffset(file, 0);
    return file;
  }

  private static Source2TextureFile _ReadVersion1(ReadOnlySpan<byte> block) {
    if (block.Length < TextureHeaderSize)
      throw new InvalidDataException("The VTEX header is truncated.");

    var version = BinaryPrimitives.ReadUInt16LittleEndian(block);
    if (version != 1)
      throw new InvalidDataException($"VTEX version {version} is not known.");

    var file = new Source2TextureFile {
      TextureVersion = version,
      Flags = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]),
      Width = BinaryPrimitives.ReadUInt16LittleEndian(block[20..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(block[22..]),
      Depth = BinaryPrimitives.ReadUInt16LittleEndian(block[24..]),
      Format = (Source2TextureFormat)block[26],
      MipCount = block[27],
    };

    var extraOffset = 32L + BinaryPrimitives.ReadUInt32LittleEndian(block[32..]);
    var extraCount = BinaryPrimitives.ReadUInt32LittleEndian(block[36..]);
    if (extraCount == 0)
      return file;
    if (extraCount > MaxExtraData || extraOffset + extraCount * 12 > block.Length)
      throw new InvalidDataException("The VTEX extra-data list lies outside the DATA block.");

    for (var i = 0; i < extraCount; ++i) {
      var entry = (int)extraOffset + i * 12;
      var type = BinaryPrimitives.ReadUInt32LittleEndian(block[entry..]);
      var at = entry + 4L + BinaryPrimitives.ReadUInt32LittleEndian(block[(entry + 4)..]);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(block[(entry + 8)..]);
      if (at + size > block.Length)
        throw new InvalidDataException($"VTEX extra data {type} lies outside the DATA block.");

      var extra = block.Slice((int)at, (int)size);
      if (type == ExtraMetadata && extra.Length >= 6) {
        int displayWidth = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
        int displayHeight = BinaryPrimitives.ReadUInt16LittleEndian(extra[4..]);

        // The display rect is authored against the source image and is used only when it fits.
        if (displayWidth > 0 && displayHeight > 0 && file.Width >= displayWidth && file.Height >= displayHeight)
          file = file with { DisplayWidth = displayWidth, DisplayHeight = displayHeight };
      } else if (type == ExtraCompressedMipSize) {
        if (extra.Length < 12)
          throw new InvalidDataException("The VTEX compressed-mip-size record is truncated.");

        var method = BinaryPrimitives.ReadUInt32LittleEndian(extra);
        if (method > 2)
          throw new InvalidDataException($"VTEX mip compression method {method} is not known.");

        var sizesAt = at + 4 + BinaryPrimitives.ReadUInt32LittleEndian(extra[4..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(extra[8..]);
        if (count > 255 || sizesAt + count * 4 > block.Length)
          throw new InvalidDataException("The VTEX compressed mip sizes lie outside the DATA block.");

        var sizes = new int[count];
        for (var m = 0; m < count; ++m) {
          sizes[m] = BinaryPrimitives.ReadInt32LittleEndian(block[(int)(sizesAt + m * 4)..]);
          if (sizes[m] < 0)
            throw new InvalidDataException("A VTEX compressed mip size is negative.");
        }

        file = file with { MipCompression = (Source2MipCompression)method, CompressedMipSizes = sizes };
      }
    }

    return file;
  }

  /// <summary>Resource version 0 keeps an older, NTRO-described header with its own format numbers.</summary>
  private static Source2TextureFile _ReadLegacy(ReadOnlySpan<byte> block, bool hasNtro) {
    if (!hasNtro)
      throw new InvalidDataException("A version 0 resource without an NTRO block is not a texture this reader knows.");
    if (block.Length < LegacyHeaderSize)
      throw new InvalidDataException("The legacy VTEX header is truncated.");

    var legacy = (sbyte)block[6];
    var format = legacy switch {
      0 => Source2TextureFormat.Rgba8888,
      5 => Source2TextureFormat.I8,
      13 => Source2TextureFormat.Dxt1,
      15 => Source2TextureFormat.Dxt5,
      _ => throw new NotSupportedException($"Legacy VTEX image format {legacy} is not decoded (RGBA8888, I8, DXT1 and DXT5 are)."),
    };

    return new() {
      TextureVersion = 0,
      Width = BinaryPrimitives.ReadUInt16LittleEndian(block),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]),
      Depth = BinaryPrimitives.ReadUInt16LittleEndian(block[4..]),
      Format = format,
      MipCount = block[7],

      // These flags start four bits higher than in version 1.
      Flags = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(block[14..]) >> 4),
    };
  }

  private static void _CheckFormat(Source2TextureFile file) {
    if (file.Width == 0 || file.Height == 0)
      throw new InvalidDataException($"A VTEX texture of {file.Width}×{file.Height} has no area.");
    if (file.MipCount is 0 or > 16)
      throw new InvalidDataException($"A VTEX texture cannot have {file.MipCount} mip levels.");
    if (file.Format is Source2TextureFormat.Unknown or > Source2TextureFormat.R8Unorm)
      throw new InvalidDataException($"VTEX format {(int)file.Format} does not exist.");
    if (file.CompressedMipSizes is { } sizes && sizes.Length < file.MipCount)
      throw new InvalidDataException($"The VTEX header has {file.MipCount} mip levels but only {sizes.Length} compressed sizes.");
  }
}
