using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tex0;

/// <summary>Reads Wii TEX0 textures from bytes, streams, or file paths, and PLT0 palettes beside them.</summary>
public static class Tex0Reader {

  /// <summary>The largest side the GX texture unit addresses.</summary>
  public const int MaxDimension = 1024;

  /// <summary>Reads a texture and, when it is indexed, the <c>.plt0</c> palette of the same name beside it.</summary>
  public static Tex0File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TEX0 texture not found.", file.FullName);

    var texture = FromBytes(File.ReadAllBytes(file.FullName));
    if (GxTextureCodec.PaletteEntries(texture.Format) == 0)
      return texture;

    var sidecar = new FileInfo(Path.ChangeExtension(file.FullName, ".plt0"));
    return sidecar.Exists && sidecar.Length < 1 << 20 && Plt0.TryRead(File.ReadAllBytes(sidecar.FullName), out var format, out var palette, out _)
      ? texture with { PaletteFormat = format, PaletteData = palette }
      : texture;
  }

  public static Tex0File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Tex0File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Checks magic, version, format and size, from the first 0x34 bytes.</summary>
  internal static bool TryReadHeader(ReadOnlySpan<byte> data, out GxTextureFormat format, out int width, out int height, out string? problem) {
    format = default;
    width = height = 0;
    problem = null;
    if (data.Length < 0x34 || !data.StartsWith("TEX0"u8)) {
      problem = "Not a TEX0 texture: the magic is missing.";
      return false;
    }

    var version = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (version is not (1 or 3)) {
      problem = $"TEX0 version {version} is not supported: versions 1 and 3 share the one-section layout read here; version 2 has two sections.";
      return false;
    }

    var raw = BinaryPrimitives.ReadUInt32BigEndian(data[0x20..]);
    format = (GxTextureFormat)raw;
    width = BinaryPrimitives.ReadUInt16BigEndian(data[0x1C..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[0x1E..]);
    if (raw > 0xFF || !GxTextureCodec.IsKnown(format)) {
      problem = $"TEX0 image format 0x{raw:X} is not a GX texture format.";
      return false;
    }

    if (width is 0 or > MaxDimension || height is 0 or > MaxDimension) {
      problem = $"A TEX0 texture of {width}x{height} is no size; sides run from 1 to {MaxDimension}.";
      return false;
    }

    return true;
  }

  public static Tex0File FromSpan(ReadOnlySpan<byte> data) {
    if (!TryReadHeader(data, out var format, out var width, out var height, out var problem))
      throw new InvalidDataException(problem);

    var flags = BinaryPrimitives.ReadUInt32BigEndian(data[0x18..]);
    var indexed = GxTextureCodec.PaletteEntries(format) > 0;
    if (((flags & Tex0File.IndexedFlag) != 0) != indexed)
      throw new InvalidDataException($"The TEX0 colour-index flag ({flags & 1}) contradicts format {format}.");

    var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(data[0x10..]);
    var imageCount = BinaryPrimitives.ReadUInt32BigEndian(data[0x24..]);
    var minLod = BinaryPrimitives.ReadSingleBigEndian(data[0x28..]);
    var maxLod = BinaryPrimitives.ReadSingleBigEndian(data[0x2C..]);

    // As NW4R reads it: the image count, but no more levels than the largest LOD admits.
    var byLod = float.IsFinite(maxLod) ? Math.Ceiling(Math.Clamp(maxLod + 1.0, 1.0, 64.0)) : 1.0;
    var levels = (int)Math.Clamp(Math.Min(imageCount, byLod), 1, GxTextureCodec.FullChainLevels(width, height));
    var chain = GxTextureCodec.GetMipChainSize(format, width, height, levels);
    if (dataOffset < 0x34 || dataOffset > data.Length || chain > data.Length - dataOffset)
      throw new InvalidDataException($"{levels} level(s) of a {width}x{height} TEX0 texture in {format} need {chain} bytes at 0x{dataOffset:X}; the file has {data.Length}.");

    var at = (int)dataOffset;
    var first = (int)GxTextureCodec.GetDataSize(format, width, height);
    var texture = data.Slice(at, first).ToArray();
    at += first;
    var mipMaps = new byte[levels - 1][];
    for (var level = 1; level < levels; ++level) {
      var size = (int)GxTextureCodec.GetLevelSize(format, width, height, level);
      mipMaps[level - 1] = data.Slice(at, size).ToArray();
      at += size;
    }

    return new() {
      Version = BinaryPrimitives.ReadUInt32BigEndian(data[8..]),
      BrresOffset = BinaryPrimitives.ReadInt32BigEndian(data[0x0C..]),
      Name = ReadName(data, BinaryPrimitives.ReadUInt32BigEndian(data[0x14..])),
      Flags = flags,
      Width = width,
      Height = height,
      Format = format,
      ImageCount = imageCount,
      MinLod = minLod,
      MaxLod = maxLod,
      PathOffset = BinaryPrimitives.ReadUInt32BigEndian(data[0x30..]),
      TextureData = texture,
      MipMaps = mipMaps,
    };
  }

  /// <summary>A name in the BRRES string pool: a nul-terminated string at <paramref name="offset"/>; <c>null</c> when outside the data.</summary>
  internal static string? ReadName(ReadOnlySpan<byte> data, uint offset) {
    if (offset == 0 || offset >= data.Length)
      return null;

    var rest = data[(int)offset..];
    var end = rest.IndexOf((byte)0);
    return end < 0 ? null : Encoding.ASCII.GetString(rest[..end]);
  }
}
