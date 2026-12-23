using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Gxt;

/// <summary>Reads PS Vita GXT texture containers from bytes, streams, or file paths.</summary>
public static class GxtReader {

  internal const int HeaderSize = 0x20;
  internal const int TextureInfoSize = 0x20;
  internal const int P4PaletteSize = 16 * 4;
  internal const int P8PaletteSize = 256 * 4;

  internal const uint Version101 = 0x10000001;
  internal const uint Version201 = 0x10000002;

  public static GxtFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GXT file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GxtFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GxtFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GxtFile FromSpan(ReadOnlySpan<byte> data) {
    var (version, count, dataOffset, dataSize, p4Count, p8Count) = _Header(data);

    var textures = new List<GxtTexture>(count);
    for (var i = 0; i < count; ++i) {
      var info = _TextureInfo(data, HeaderSize + i * TextureInfoSize, version);
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[(HeaderSize + i * TextureInfoSize)..]);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(HeaderSize + i * TextureInfoSize + 4)..]);
      if (offset > (uint)data.Length || size > (uint)data.Length - offset)
        throw new InvalidDataException($"GXT texture {i} lies outside the file ({offset} + {size} of {data.Length}).");

      textures.Add(info with { Data = data.Slice((int)offset, (int)size).ToArray() });
    }

    // The shared palettes close the texture data region: every P4 palette, then every P8 one.
    var palettesSize = (long)p4Count * P4PaletteSize + (long)p8Count * P8PaletteSize;
    var regionEnd = (long)dataOffset + dataSize;
    if (palettesSize > dataSize || regionEnd > data.Length)
      throw new InvalidDataException($"The GXT palettes ({p4Count} P4, {p8Count} P8) do not fit the texture data region.");

    var at = (int)(regionEnd - palettesSize);
    var p4 = new List<byte[]>(p4Count);
    for (var i = 0; i < p4Count; ++i, at += P4PaletteSize)
      p4.Add(data.Slice(at, P4PaletteSize).ToArray());
    var p8 = new List<byte[]>(p8Count);
    for (var i = 0; i < p8Count; ++i, at += P8PaletteSize)
      p8.Add(data.Slice(at, P8PaletteSize).ToArray());

    var infoEnd = HeaderSize + count * TextureInfoSize;
    var extra = dataOffset > infoEnd ? data[infoEnd..(int)dataOffset].ToArray() : [];
    return new() { Version = version, Textures = textures, P4Palettes = p4, P8Palettes = p8, Extra = extra };
  }

  /// <summary>Reads the header and the first texture-info record without touching texture data.</summary>
  internal static bool TryReadInfo(ReadOnlySpan<byte> data, out uint version, out int count, out GxtTexture first) {
    version = 0;
    count = 0;
    first = new();
    try {
      if (data.Length < HeaderSize + TextureInfoSize || !data.StartsWith("GXT\0"u8))
        return false;

      version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
      if (version is not (GxtFile.Version301 or Version201 or Version101))
        return false;

      count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[8..]), int.MaxValue);
      if (count == 0)
        return false;

      first = _TextureInfo(data, HeaderSize, version);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static (uint Version, int Count, uint DataOffset, uint DataSize, int P4, int P8) _Header(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("Data too small for a GXT header.");
    if (!data.StartsWith("GXT\0"u8))
      throw new InvalidDataException("Not a GXT file: the signature is not GXT\\0.");

    var version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (version is not (GxtFile.Version301 or Version201 or Version101))
      throw new NotSupportedException($"GXT header version 0x{version:X8} is not read; 1.01, 2.01 and 3.01 are.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var p4 = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
    var p8 = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);

    // Every count is checked against the bytes that would have to hold it before any list is sized.
    if (count == 0 || count > (uint)(data.Length - HeaderSize) / TextureInfoSize)
      throw new InvalidDataException($"The GXT header claims {count} textures, which the file cannot hold.");
    if (dataOffset < HeaderSize + count * TextureInfoSize || dataOffset > (uint)data.Length)
      throw new InvalidDataException($"The GXT texture data offset {dataOffset} overlaps the header or lies past the end.");
    if (dataSize > (uint)data.Length - dataOffset)
      throw new InvalidDataException($"The GXT texture data region ({dataSize} bytes at {dataOffset}) runs past the end of the file.");
    if (p4 > dataSize / P4PaletteSize || p8 > dataSize / P8PaletteSize)
      throw new InvalidDataException("The GXT header claims more palettes than its data region holds.");

    return (version, (int)count, dataOffset, dataSize, (int)p4, (int)p8);
  }

  /// <summary>One texture-info record; the control words differ by header version.</summary>
  /// <remarks>
  /// 3.01 is the SDK header's layout: type, format, width and height, mip count. For 1.01 and 2.01
  /// GXTConvert reads the format's base nibble from the second control word, power-of-two
  /// dimensions from its exponents and the type from the third word; no file of either version was
  /// available to confirm that.
  /// </remarks>
  private static GxtTexture _TextureInfo(ReadOnlySpan<byte> data, int at, uint version) {
    if (at + TextureInfoSize > data.Length)
      throw new InvalidDataException("Data too small for the GXT texture-info records.");

    var record = data.Slice(at, TextureInfoSize);
    var paletteIndex = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
    var flags = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
    var w0 = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
    var w1 = BinaryPrimitives.ReadUInt32LittleEndian(record[20..]);
    var w2 = BinaryPrimitives.ReadUInt32LittleEndian(record[24..]);

    if (version == GxtFile.Version301)
      return new() {
        Type = w0, Format = w1, Width = (int)(w2 & 0xFFFF), Height = (int)(w2 >> 16),
        MipCount = Math.Max(1, (int)record[28]), PaletteIndex = paletteIndex, Flags = flags,
      };

    return new() {
      Type = w2, Format = 0x80000000 | (w1 >> 24 & 0xF) << 24,
      Width = 1 << (int)(w1 >> 16 & 0xF), Height = 1 << (int)(w1 & 0xF),
      PaletteIndex = paletteIndex, Flags = flags,
    };
  }
}
