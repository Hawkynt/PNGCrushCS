using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tpl;

/// <summary>Reads Nintendo TPL texture libraries from bytes, streams, or file paths.</summary>
public static class TplReader {

  public static TplFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TPL file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TplFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TplFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the picture count and the table offset, refusing a table that cannot fit.</summary>
  private static (int Count, int TableOffset) _ReadHeader(ReadOnlySpan<byte> data) {
    if (data.Length < TplFile.HeaderSize || BinaryPrimitives.ReadUInt32BigEndian(data) != TplFile.Magic)
      throw new InvalidDataException("Not a TPL file: the magic 00 20 AF 30 is missing.");

    var count = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var table = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (table < TplFile.HeaderSize || table > data.Length)
      throw new InvalidDataException($"The TPL image table at 0x{table:X} lies outside the {data.Length}-byte file.");

    if (count == 0 || count > (data.Length - table) / 8)
      throw new InvalidDataException($"A TPL image table of {count} entries does not fit in the {data.Length}-byte file.");

    return ((int)count, (int)table);
  }

  /// <summary>The picture count and the size and format of the first picture, from as few bytes as hold them.</summary>
  internal static (int Count, GxTextureFormat Format, int Width, int Height) ReadFirstImageHeader(ReadOnlySpan<byte> data) {
    var (count, table) = _ReadHeader(data);
    var header = _ImageHeader(data, BinaryPrimitives.ReadUInt32BigEndian(data[table..]));
    var format = _Format(header);
    return (count, format, BinaryPrimitives.ReadUInt16BigEndian(header[2..]), BinaryPrimitives.ReadUInt16BigEndian(header));
  }

  private static ReadOnlySpan<byte> _ImageHeader(ReadOnlySpan<byte> data, uint offset) {
    if (offset < TplFile.HeaderSize || offset > data.Length || data.Length - offset < TplFile.ImageHeaderSize)
      throw new InvalidDataException($"A TPL image header at 0x{offset:X} runs past the end of the {data.Length}-byte file.");

    return data.Slice((int)offset, TplFile.ImageHeaderSize);
  }

  private static GxTextureFormat _Format(ReadOnlySpan<byte> header) {
    var raw = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
    if (raw > 0xFF || !GxTextureCodec.IsKnown((GxTextureFormat)raw))
      throw new InvalidDataException($"TPL image format 0x{raw:X} is not a GX texture format.");

    return (GxTextureFormat)raw;
  }

  public static TplFile FromSpan(ReadOnlySpan<byte> data) {
    var (count, table) = _ReadHeader(data);
    TplExtension? extension = null;
    if (table >= TplFile.ExtendedHeaderSize && BinaryPrimitives.ReadUInt32BigEndian(data[0x0C..]) == TplFile.ExtensionMagic)
      extension = new(BinaryPrimitives.ReadUInt32BigEndian(data[0x10..]), BinaryPrimitives.ReadUInt32BigEndian(data[0x14..]), BinaryPrimitives.ReadUInt32BigEndian(data[0x18..]));

    var images = new TplImage[count];
    for (var i = 0; i < count; ++i) {
      var imageOffset = BinaryPrimitives.ReadUInt32BigEndian(data[(table + i * 8)..]);
      var paletteOffset = BinaryPrimitives.ReadUInt32BigEndian(data[(table + i * 8 + 4)..]);
      images[i] = _ReadImage(data, i, imageOffset, paletteOffset);
    }

    return new() { Images = images, Extension = extension };
  }

  private static TplImage _ReadImage(ReadOnlySpan<byte> data, int index, uint imageOffset, uint paletteOffset) {
    var header = _ImageHeader(data, imageOffset);
    var format = _Format(header);
    var height = BinaryPrimitives.ReadUInt16BigEndian(header);
    var width = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException($"TPL picture {index} of {width}x{height} is no size.");

    var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
    var first = GxTextureCodec.GetDataSize(format, width, height);
    if (dataOffset > data.Length || first > data.Length - dataOffset)
      throw new InvalidDataException($"TPL picture {index}, {width}x{height} in {format}, needs {first} bytes at 0x{dataOffset:X}; the file has {data.Length}.");

    // The file holds levels 0 to MaxLOD; a chain cut short by the end of the file keeps its whole levels.
    var maxLod = header[0x22];
    var levels = Math.Min(maxLod + 1, GxTextureCodec.FullChainLevels(width, height));
    var texels = data[(int)dataOffset..];
    var texture = texels[..(int)first].ToArray();
    var at = (int)first;
    var mipMaps = new System.Collections.Generic.List<byte[]>();
    for (var level = 1; level < levels; ++level) {
      var size = (int)GxTextureCodec.GetLevelSize(format, width, height, level);
      if (size > texels.Length - at)
        break;

      mipMaps.Add(texels.Slice(at, size).ToArray());
      at += size;
    }

    byte[]? palette = null;
    GxPaletteFormat paletteFormat = default;
    byte paletteUnpacked = 0, palettePadding = 0;
    if (paletteOffset != 0) {
      if (paletteOffset > data.Length || data.Length - paletteOffset < TplFile.PaletteHeaderSize)
        throw new InvalidDataException($"The palette header of TPL picture {index} at 0x{paletteOffset:X} runs past the end of the file.");

      var paletteHeader = data.Slice((int)paletteOffset, TplFile.PaletteHeaderSize);
      var entries = BinaryPrimitives.ReadUInt16BigEndian(paletteHeader);
      paletteUnpacked = paletteHeader[2];
      palettePadding = paletteHeader[3];
      var rawFormat = BinaryPrimitives.ReadUInt32BigEndian(paletteHeader[4..]);
      if (rawFormat > 0xFF || !GxTextureCodec.IsKnown((GxPaletteFormat)rawFormat))
        throw new InvalidDataException($"TPL palette format 0x{rawFormat:X} of picture {index} is not a GX palette format.");

      paletteFormat = (GxPaletteFormat)rawFormat;
      var paletteData = BinaryPrimitives.ReadUInt32BigEndian(paletteHeader[8..]);
      if (paletteData > data.Length || entries * 2L > data.Length - paletteData)
        throw new InvalidDataException($"The {entries}-colour palette of TPL picture {index} at 0x{paletteData:X} runs past the end of the file.");

      palette = data.Slice((int)paletteData, entries * 2).ToArray();
    }

    return new() {
      Format = format,
      Width = width,
      Height = height,
      WrapS = BinaryPrimitives.ReadUInt32BigEndian(header[0x0C..]),
      WrapT = BinaryPrimitives.ReadUInt32BigEndian(header[0x10..]),
      MinFilter = BinaryPrimitives.ReadUInt32BigEndian(header[0x14..]),
      MagFilter = BinaryPrimitives.ReadUInt32BigEndian(header[0x18..]),
      LodBias = BinaryPrimitives.ReadSingleBigEndian(header[0x1C..]),
      EdgeLod = header[0x20],
      MinLod = header[0x21],
      MaxLod = maxLod,
      Unpacked = header[0x23],
      PaletteFormat = paletteFormat,
      PaletteUnpacked = paletteUnpacked,
      PalettePadding = palettePadding,
      PaletteData = palette,
      TextureData = texture,
      MipMaps = [.. mipMaps],
    };
  }
}
