using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.PicaTexture;

namespace FileFormat.Ctpk;

/// <summary>A Nintendo 3DS CTR texture package: named PICA200 textures with their mip chains.</summary>
/// <remarks>See SPEC.md for the layout and its sources.</remarks>
[FormatMagicBytes([0x43, 0x54, 0x50, 0x4B])]
[FormatMimeType("image/x-nintendo-ctpk")]
public sealed record CtpkFile : IImageFormatReader<CtpkFile>, IImageToRawImage<CtpkFile>, IImageFromRawImage<CtpkFile>, IImageFormatWriter<CtpkFile>, IImageInfoReader<CtpkFile>, IMultiImageFileFormat<CtpkFile> {

  internal const int HeaderSize = 0x20;
  internal const int EntrySize = 0x20;
  internal const int DataAlignment = 0x80;

  /// <summary>The version every known package carries.</summary>
  public const ushort DefaultVersion = 1;

  /// <summary>The largest texture side the PICA200 samples.</summary>
  public const int MaxDimension = 1024;

  static string IImageFormatMetadata<CtpkFile>.PrimaryExtension => ".ctpk";
  static string[] IImageFormatMetadata<CtpkFile>.FileExtensions => [".ctpk"];
  static FormatCapability IImageFormatMetadata<CtpkFile>.Capabilities => FormatCapability.MultiImage;
  static byte[] IImageFormatWriter<CtpkFile>.ToBytes(CtpkFile file) => ToBytes(file);

  /// <summary>The header's version field.</summary>
  public ushort Version { get; init; } = DefaultVersion;

  /// <summary>The textures in entry order.</summary>
  public IReadOnlyList<CtpkTexture> Textures { get; init; } = [];

  private static Encoding _NameEncoding => CodePagesEncodingProvider.Instance.GetEncoding(932) ?? Encoding.Latin1;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize + EntrySize || !header.StartsWith("CTPK"u8))
      return null;

    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    var entry = header[HeaderSize..];
    var format = (PicaTextureFormat)BinaryPrimitives.ReadUInt32LittleEndian(entry[0x0C..]);
    if (count == 0 || BinaryPrimitives.ReadUInt32LittleEndian(entry[0x0C..]) > 0xFF || !PicaTextureCodec.IsDefined(format))
      return null;

    return new(
      BinaryPrimitives.ReadUInt16LittleEndian(entry[0x10..]),
      BinaryPrimitives.ReadUInt16LittleEndian(entry[0x12..]),
      PicaTextureCodec.BitsPerPixel(format), "RGBA", format.ToString(), count);
  }

  public static CtpkFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith("CTPK"u8))
      throw new InvalidDataException("Not a CTPK file: the CTPK signature is missing.");

    var version = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var textureOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    var textureSize = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    var hashOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var infoOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);

    if (count == 0)
      throw new InvalidDataException("CTPK package lists no textures.");
    if (HeaderSize + (long)count * EntrySize > data.Length)
      throw new InvalidDataException($"CTPK lists {count} textures but the file ends inside their entries.");
    if (textureOffset > data.Length || textureSize > data.Length - textureOffset)
      throw new InvalidDataException("CTPK texture data section lies outside the file.");
    if (hashOffset + (long)count * 8 > data.Length || infoOffset + (long)count * 4 > data.Length)
      throw new InvalidDataException("CTPK hash or conversion-info section lies outside the file.");

    var section = data.Slice((int)textureOffset, (int)textureSize);
    var hashes = new Dictionary<int, uint>();
    for (var i = 0; i < count; ++i) {
      var hash = data.Slice((int)hashOffset + i * 8, 8);
      hashes.TryAdd((int)BinaryPrimitives.ReadUInt32LittleEndian(hash[4..]), BinaryPrimitives.ReadUInt32LittleEndian(hash));
    }

    var textures = new CtpkTexture[count];
    for (var i = 0; i < count; ++i) {
      var entry = data.Slice(HeaderSize + i * EntrySize, EntrySize);
      var nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
      var formatCode = BinaryPrimitives.ReadUInt32LittleEndian(entry[0x0C..]);
      var width = BinaryPrimitives.ReadUInt16LittleEndian(entry[0x10..]);
      var height = BinaryPrimitives.ReadUInt16LittleEndian(entry[0x12..]);
      var mips = entry[0x14];

      if (formatCode > 0xFF || !PicaTextureCodec.IsDefined((PicaTextureFormat)formatCode))
        throw new InvalidDataException($"CTPK texture {i} has format {formatCode}, which is not a PICA texture format.");
      var format = (PicaTextureFormat)formatCode;
      if (width is 0 or > MaxDimension || height is 0 or > MaxDimension || width % 8 != 0 || height % 8 != 0)
        throw new InvalidDataException($"CTPK texture {i} is {width}x{height}; sides must be multiples of 8 up to {MaxDimension}.");
      if (mips == 0)
        throw new InvalidDataException($"CTPK texture {i} has no mip levels.");
      if (offset > section.Length || size > section.Length - offset)
        throw new InvalidDataException($"CTPK texture {i} lies outside the texture data section.");

      var texture = new CtpkTexture { Width = width, Height = height, Format = format, MipLevels = mips };
      var needed = texture.MipSize(0);
      if (needed > size)
        throw new InvalidDataException($"CTPK texture {i} needs {needed} bytes but its entry gives {size}.");

      var name = nameOffset < data.Length ? data[(int)nameOffset..] : [];
      var end = name.IndexOf((byte)0);
      name = end < 0 ? name : name[..end];
      var info = data.Slice((int)infoOffset + i * 4, 4);

      textures[i] = texture with {
        Name = _NameEncoding.GetString(name),
        NameBytes = name.ToArray(),
        NameHash = hashes.GetValueOrDefault(i),
        Type = entry[0x15],
        CubeDirection = BinaryPrimitives.ReadUInt16LittleEndian(entry[0x16..]),
        Timestamp = BinaryPrimitives.ReadUInt32LittleEndian(entry[0x1C..]),
        ConversionUnknown = info[1],
        Compression = info[2],
        CompressionMethod = info[3],
        Data = section.Slice((int)offset, (int)size).ToArray(),
      };
    }

    return new() { Version = version, Textures = textures };
  }

  public static byte[] ToBytes(CtpkFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var textures = file.Textures;
    if (textures.Count is 0 or > ushort.MaxValue)
      throw new InvalidOperationException($"A CTPK package holds 1..{ushort.MaxValue} textures, not {textures.Count}.");

    var names = new byte[textures.Count][];
    for (var i = 0; i < textures.Count; ++i) {
      _Validate(textures[i], i);
      names[i] = textures[i].NameBytes.Length > 0 ? textures[i].NameBytes : _NameEncoding.GetBytes(textures[i].Name);
    }

    // Header, entries, every entry's mip sizes, the names, then hashes, conversion info and data.
    var position = HeaderSize + textures.Count * EntrySize;
    var sizesOffset = position;
    foreach (var texture in textures)
      position += texture.MipLevels * 4;

    var nameOffsets = new int[textures.Count];
    for (var i = 0; i < textures.Count; ++i) {
      nameOffsets[i] = position;
      position += names[i].Length + 1;
    }

    var hashOffset = _Align(position, 8);
    var infoOffset = hashOffset + textures.Count * 8;
    var dataOffset = _Align(infoOffset + textures.Count * 4, DataAlignment);
    var textureOffsets = new int[textures.Count];
    position = 0;
    for (var i = 0; i < textures.Count; ++i) {
      textureOffsets[i] = position;
      position = _Align(position + textures[i].Data.Length, DataAlignment);
    }

    var output = new byte[dataOffset + position];
    var span = output.AsSpan();
    "CTPK"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt16LittleEndian(span[4..], file.Version);
    BinaryPrimitives.WriteUInt16LittleEndian(span[6..], (ushort)textures.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)dataOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)position);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)hashOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)infoOffset);

    var sizes = sizesOffset;
    var hashes = new (uint Hash, int Index)[textures.Count];
    for (var i = 0; i < textures.Count; ++i) {
      var texture = textures[i];
      var entry = span.Slice(HeaderSize + i * EntrySize, EntrySize);
      BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)nameOffsets[i]);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)texture.Data.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)textureOffsets[i]);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[0x0C..], (uint)texture.Format);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[0x10..], (ushort)texture.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[0x12..], (ushort)texture.Height);
      entry[0x14] = (byte)texture.MipLevels;
      entry[0x15] = texture.Type;
      BinaryPrimitives.WriteUInt16LittleEndian(entry[0x16..], texture.CubeDirection);
      // The bitmap-size array is addressed in 32-bit words from the start of the file.
      BinaryPrimitives.WriteUInt32LittleEndian(entry[0x18..], (uint)(sizes / 4));
      BinaryPrimitives.WriteUInt32LittleEndian(entry[0x1C..], texture.Timestamp);

      for (var level = 0; level < texture.MipLevels; ++level, sizes += 4)
        BinaryPrimitives.WriteUInt32LittleEndian(span[sizes..], (uint)texture.MipSize(level));

      names[i].CopyTo(span[nameOffsets[i]..]);
      hashes[i] = (texture.NameBytes.Length > 0 && texture.NameHash != 0 ? texture.NameHash : Crc32(names[i]), i);

      var info = span.Slice(infoOffset + i * 4, 4);
      info[0] = (byte)texture.Format;
      info[1] = texture.ConversionUnknown;
      info[2] = texture.Compression;
      info[3] = texture.CompressionMethod;

      texture.Data.CopyTo(span[(dataOffset + textureOffsets[i])..]);
    }

    // Lookups go by hash, so the section is sorted by it.
    Array.Sort(hashes, (a, b) => a.Hash != b.Hash ? a.Hash.CompareTo(b.Hash) : a.Index.CompareTo(b.Index));
    for (var i = 0; i < hashes.Length; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[(hashOffset + i * 8)..], hashes[i].Hash);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(hashOffset + i * 8 + 4)..], (uint)hashes[i].Index);
    }

    return output;
  }

  private static void _Validate(CtpkTexture texture, int index) {
    if (!PicaTextureCodec.IsDefined(texture.Format))
      throw new InvalidOperationException($"CTPK texture {index}: {texture.Format} is not a PICA texture format.");
    if (texture.Width is <= 0 or > MaxDimension || texture.Height is <= 0 or > MaxDimension || texture.Width % 8 != 0 || texture.Height % 8 != 0)
      throw new InvalidOperationException($"CTPK texture {index} is {texture.Width}x{texture.Height}; sides must be multiples of 8 up to {MaxDimension}.");
    if (texture.MipLevels is < 1 or > 0xFF)
      throw new InvalidOperationException($"CTPK texture {index} has {texture.MipLevels} mip levels.");

    var size = 0L;
    for (var level = 0; level < texture.MipLevels; ++level)
      size += texture.MipSize(level);
    if (texture.Data == null || texture.Data.Length < size)
      throw new InvalidOperationException($"CTPK texture {index} needs {size} bytes for its {texture.MipLevels} mip levels.");
  }

  private static int _Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

  /// <summary>The CRC-32 (reflected, polynomial 0xEDB88320) the hash section keys names by.</summary>
  internal static uint Crc32(ReadOnlySpan<byte> data) {
    var crc = 0xFFFFFFFFu;
    foreach (var b in data) {
      crc ^= b;
      for (var bit = 0; bit < 8; ++bit)
        crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
    }

    return ~crc;
  }

  public static int ImageCount(CtpkFile file) => file.Textures.Count;

  /// <summary>Decodes the largest mip level of one texture to top-down RGBA32.</summary>
  public static RawImage ToRawImage(CtpkFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if ((uint)index >= (uint)file.Textures.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var texture = file.Textures[index];
    return new() {
      Width = texture.Width,
      Height = texture.Height,
      Format = PixelFormat.Rgba32,
      PixelData = PicaTextureCodec.Decode(texture.Data, texture.Width, texture.Height, texture.Format),
    };
  }

  public static RawImage ToRawImage(CtpkFile file) => ToRawImage(file, 0);

  /// <summary>Packs one picture as RGBA8, or RGB8 when it has no alpha; sides must be multiples of 8.</summary>
  public static CtpkFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return FromRawImages([(image, "texture")], PicaTextureCodec.LosslessFormat(image));
  }

  /// <summary>Packs named pictures in one uncompressed PICA format, one mip level each.</summary>
  public static CtpkFile FromRawImages(IReadOnlyList<(RawImage Image, string Name)> images, PicaTextureFormat format) {
    ArgumentNullException.ThrowIfNull(images);
    var textures = new CtpkTexture[images.Count];
    for (var i = 0; i < images.Count; ++i) {
      var (image, name) = images[i];
      if (image.Width is <= 0 or > MaxDimension || image.Height is <= 0 or > MaxDimension || image.Width % 8 != 0 || image.Height % 8 != 0)
        throw new ArgumentException($"CTPK textures need sides that are multiples of 8 up to {MaxDimension}, not {image.Width}x{image.Height}.", nameof(images));

      var nameBytes = _NameEncoding.GetBytes(name);
      textures[i] = new() {
        Name = name,
        NameBytes = nameBytes,
        NameHash = Crc32(nameBytes),
        Format = format,
        Width = image.Width,
        Height = image.Height,
        Data = PicaTextureCodec.Encode(image.ToRgba32(), image.Width, image.Height, format),
      };
    }

    return new() { Textures = textures };
  }
}
