using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Bti;

/// <summary>Reads Nintendo GameCube BTI textures from bytes, streams, or file paths.</summary>
public static class BtiReader {

  public static BtiFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("BTI texture not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static BtiFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static BtiFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Checks the fields of the header that have to hold in every BTI file and reads the size.</summary>
  internal static bool TryReadHeader(ReadOnlySpan<byte> data, out GxTextureFormat format, out int width, out int height) {
    format = default;
    width = height = 0;
    if (data.Length < BtiFile.HeaderSize)
      return false;

    format = (GxTextureFormat)data[0];
    width = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    return GxTextureCodec.IsKnown(format)
      && width is > 0 and <= BtiFile.MaxDimension
      && height is > 0 and <= BtiFile.MaxDimension
      && data[6] <= 2 && data[7] <= 2;
  }

  public static BtiFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < BtiFile.HeaderSize)
      throw new InvalidDataException($"A BTI header takes {BtiFile.HeaderSize} bytes; {data.Length} were given.");

    if (!TryReadHeader(data, out var format, out var width, out var height)) {
      if (!GxTextureCodec.IsKnown((GxTextureFormat)data[0]))
        throw new InvalidDataException($"BTI image format 0x{data[0]:X2} is not a GX texture format.");

      if (data[6] > 2 || data[7] > 2)
        throw new InvalidDataException($"BTI wrap modes {data[6]} and {data[7]} are not GX wrap modes.");

      throw new InvalidDataException($"A BTI texture of {width}x{height} is no size; sides run from 1 to {BtiFile.MaxDimension}.");
    }

    var paletteFormat = (GxPaletteFormat)data[9];
    var paletteCount = BinaryPrimitives.ReadUInt16BigEndian(data[0x0A..]);
    var paletteOffset = BinaryPrimitives.ReadUInt32BigEndian(data[0x0C..]);
    var levels = Math.Max(1, (int)data[0x18]);
    var imageOffset = BinaryPrimitives.ReadUInt32BigEndian(data[0x1C..]);

    var maxLevels = GxTextureCodec.FullChainLevels(width, height);
    if (levels > maxLevels)
      throw new InvalidDataException($"A {width}x{height} BTI texture has at most {maxLevels} levels; the header gives {levels}.");

    var chain = GxTextureCodec.GetMipChainSize(format, width, height, levels);
    if (imageOffset < BtiFile.HeaderSize || imageOffset > data.Length || chain > data.Length - imageOffset)
      throw new InvalidDataException($"{levels} level(s) of a {width}x{height} BTI texture in {format} need {chain} bytes at 0x{imageOffset:X}; the file has {data.Length}.");

    byte[]? palette = null;
    if (paletteCount > 0) {
      if (GxTextureCodec.PaletteEntries(format) > 0 && !GxTextureCodec.IsKnown(paletteFormat))
        throw new InvalidDataException($"BTI palette format 0x{(byte)paletteFormat:X2} is not a GX palette format.");

      if (paletteOffset < BtiFile.HeaderSize || paletteOffset > data.Length || paletteCount * 2L > data.Length - paletteOffset)
        throw new InvalidDataException($"A BTI palette of {paletteCount} colours at 0x{paletteOffset:X} runs past the end of the {data.Length}-byte file.");

      palette = data.Slice((int)paletteOffset, paletteCount * 2).ToArray();
    }

    var at = (int)imageOffset;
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
      Format = format,
      AlphaSetting = data[1],
      Width = width,
      Height = height,
      WrapS = data[6],
      WrapT = data[7],
      PalettesEnabled = data[8],
      PaletteFormat = paletteFormat,
      PaletteData = palette,
      Reserved = data.Slice(0x10, 3).ToArray(),
      MaxAnisotropy = data[0x13],
      MinFilter = data[0x14],
      MagFilter = data[0x15],
      MinLod = (sbyte)data[0x16],
      MaxLod = (sbyte)data[0x17],
      Unknown19 = data[0x19],
      LodBias = BinaryPrimitives.ReadInt16BigEndian(data[0x1A..]),
      TextureData = texture,
      MipMaps = mipMaps,
    };
  }
}
