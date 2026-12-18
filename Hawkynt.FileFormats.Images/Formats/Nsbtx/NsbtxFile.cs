using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nsbtx;

/// <summary>A Nintendo DS NitroSystem texture archive (NSBTX): a BTX0 container with one TEX0 block.</summary>
/// <remarks>
/// Textures and palettes are listed separately and the file does not say which belong together;
/// <see cref="FindPalette"/> pairs them the way apicula and xoreos-tools do. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x42, 0x54, 0x58, 0x30])]
[FormatMimeType("image/x-nintendo-nsbtx")]
public sealed record NsbtxFile : IImageFormatReader<NsbtxFile>, IImageToRawImage<NsbtxFile>, IImageFromRawImage<NsbtxFile>, IImageFormatWriter<NsbtxFile>, IImageInfoReader<NsbtxFile>, IMultiImageFileFormat<NsbtxFile> {

  internal const int ContainerHeaderSize = 0x10;
  internal const int Tex0HeaderSize = 0x3C;
  internal const int NameSize = 16;

  /// <summary>The info-block constant every known file carries.</summary>
  internal const uint InfoConstant = 0x17F;

  /// <summary>The largest texture side the DS 3D engine addresses.</summary>
  public const int MaxDimension = 1024;

  static string IImageFormatMetadata<NsbtxFile>.PrimaryExtension => ".nsbtx";
  static string[] IImageFormatMetadata<NsbtxFile>.FileExtensions => [".nsbtx", ".btx"];
  static FormatCapability IImageFormatMetadata<NsbtxFile>.Capabilities => FormatCapability.MultiImage;
  static byte[] IImageFormatWriter<NsbtxFile>.ToBytes(NsbtxFile file) => ToBytes(file);

  /// <summary>Texture sides are 8 &lt;&lt; n up to 1024 each; 64x32 comes first.</summary>
  static VideoMode[] IImageFormatMetadata<NsbtxFile>.VideoModes => [new("Texture", _Sides())];

  private static (IntegerRange Width, IntegerRange Height)[] _Sides() {
    int[] widths = [64, 8, 16, 32, 128, 256, 512, 1024];
    int[] heights = [32, 8, 16, 64, 128, 256, 512, 1024];
    var sides = new (IntegerRange Width, IntegerRange Height)[widths.Length * heights.Length];
    for (var i = 0; i < sides.Length; ++i)
      sides[i] = (widths[i / heights.Length], heights[i % heights.Length]);

    return sides;
  }

  /// <summary>The container's version field.</summary>
  public ushort Version { get; init; } = 1;

  /// <summary>The textures in dictionary order.</summary>
  public IReadOnlyList<NsbtxTexture> Textures { get; init; } = [];

  /// <summary>The palettes in dictionary order.</summary>
  public IReadOnlyList<NsbtxPalette> Palettes { get; init; } = [];

  /// <summary>The palette data block: little-endian BGR555 colours every palette points into.</summary>
  public byte[] PaletteData { get; init; } = [];

  /// <summary>Bytes of texel data a format needs at a size (for 4x4 compression, the block words only).</summary>
  public static int DataLength(NitroTextureFormat format, int width, int height) => format switch {
    NitroTextureFormat.A3I5 or NitroTextureFormat.Palette256 or NitroTextureFormat.A5I3 => width * height,
    NitroTextureFormat.Palette4 or NitroTextureFormat.Compressed4x4 => width * height / 4,
    NitroTextureFormat.Palette16 => width * height / 2,
    NitroTextureFormat.Direct => width * height * 2,
    _ => 0,
  };

  private static bool _IsSide(int value) => value is 8 or 16 or 32 or 64 or 128 or 256 or 512 or 1024;

  // --------------------------------------------------------------------------------------------
  // Reading
  // --------------------------------------------------------------------------------------------

  private readonly record struct Tex0(int Start, int Length);

  private static Tex0? _FindTex0(ReadOnlySpan<byte> data) {
    if (data.Length < ContainerHeaderSize + 4 || !data.StartsWith("BTX0"u8) || data[4] != 0xFF || data[5] != 0xFE)
      return null;

    var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0C..]);
    var sections = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0E..]);
    if (headerSize != ContainerHeaderSize || sections == 0 || ContainerHeaderSize + sections * 4L > data.Length)
      return null;

    for (var i = 0; i < sections; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[(ContainerHeaderSize + i * 4)..]);
      if (offset > data.Length - Tex0HeaderSize || !data[(int)offset..].StartsWith("TEX0"u8))
        continue;

      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[((int)offset + 4)..]);
      return new((int)offset, (int)Math.Min(size, (uint)(data.Length - offset)));
    }

    return null;
  }

  private readonly record struct InfoEntry(byte[] Datum, string Name);

  private static InfoEntry[] _ReadInfo(ReadOnlySpan<byte> tex0, int offset, int datumSize, string what) {
    if (offset < 0 || offset + 4 > tex0.Length)
      throw new InvalidDataException($"NSBTX {what} dictionary lies outside the TEX0 block.");

    var count = tex0[offset + 1];
    // Header, then the lookup block (8 bytes and a word per entry), the data block header, data and names.
    var dataAt = offset + 4 + 8 + count * 4;
    var namesAt = dataAt + 4 + count * datumSize;
    if (tex0[offset] != 0 || namesAt + count * NameSize > tex0.Length)
      throw new InvalidDataException($"NSBTX {what} dictionary of {count} entries runs past the TEX0 block.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(tex0[dataAt..]) != datumSize)
      throw new InvalidDataException($"NSBTX {what} dictionary entries are not {datumSize} bytes.");

    var entries = new InfoEntry[count];
    for (var i = 0; i < count; ++i) {
      var name = tex0.Slice(namesAt + i * NameSize, NameSize);
      var end = name.IndexOf((byte)0);
      entries[i] = new(tex0.Slice(dataAt + 4 + i * datumSize, datumSize).ToArray(), Encoding.ASCII.GetString(end < 0 ? name : name[..end]));
    }

    return entries;
  }

  private static ReadOnlySpan<byte> _Block(ReadOnlySpan<byte> tex0, uint offset, long length, string what) {
    if (length == 0)
      return [];
    if (offset > tex0.Length || length > tex0.Length - offset)
      throw new InvalidDataException($"NSBTX {what} block lies outside the TEX0 block.");

    return tex0.Slice((int)offset, (int)length);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_FindTex0(header) is not { } found)
      return null;

    try {
      var tex0 = header.Slice(found.Start, found.Length);
      var textures = _ReadInfo(tex0, BinaryPrimitives.ReadUInt16LittleEndian(tex0[0x0E..]), 8, "texture");
      if (textures.Length == 0)
        return null;

      var parameters = BinaryPrimitives.ReadUInt32LittleEndian(textures[0].Datum);
      var format = (NitroTextureFormat)((parameters >> 26) & 7);
      var bits = format == NitroTextureFormat.None ? 0 : DataLength(format, 8, 8) * 8 / 64;
      return new(8 << (int)((parameters >> 20) & 7), 8 << (int)((parameters >> 23) & 7), bits, "RGBA", format.ToString(), textures.Length);
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static NsbtxFile FromSpan(ReadOnlySpan<byte> data) {
    var found = _FindTex0(data) ?? throw new InvalidDataException("Not an NSBTX file: no BTX0 container with a TEX0 block.");
    var tex0 = data.Slice(found.Start, found.Length);
    if (tex0.Length < Tex0HeaderSize)
      throw new InvalidDataException("NSBTX TEX0 block is shorter than its header.");

    var textureBlock = _Block(tex0, BinaryPrimitives.ReadUInt32LittleEndian(tex0[0x14..]), (long)BinaryPrimitives.ReadUInt16LittleEndian(tex0[0x0C..]) << 3, "texture data");
    var compressedLength = (long)BinaryPrimitives.ReadUInt16LittleEndian(tex0[0x1C..]) << 3;
    var compressedBlock = _Block(tex0, BinaryPrimitives.ReadUInt32LittleEndian(tex0[0x24..]), compressedLength, "compressed texture");
    var compressedInfoBlock = _Block(tex0, BinaryPrimitives.ReadUInt32LittleEndian(tex0[0x28..]), compressedLength / 2, "compressed texture info");
    var paletteBlock = _Block(tex0, BinaryPrimitives.ReadUInt32LittleEndian(tex0[0x38..]), (long)BinaryPrimitives.ReadUInt16LittleEndian(tex0[0x30..]) << 3, "palette data");

    var textureEntries = _ReadInfo(tex0, BinaryPrimitives.ReadUInt16LittleEndian(tex0[0x0E..]), 8, "texture");
    var paletteEntries = _ReadInfo(tex0, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(tex0[0x34..]), int.MaxValue), 4, "palette");

    var textures = new NsbtxTexture[textureEntries.Length];
    for (var i = 0; i < textures.Length; ++i) {
      var parameters = BinaryPrimitives.ReadUInt32LittleEndian(textureEntries[i].Datum);
      var format = (NitroTextureFormat)((parameters >> 26) & 7);
      var width = 8 << (int)((parameters >> 20) & 7);
      var height = 8 << (int)((parameters >> 23) & 7);
      var offset = (parameters & 0xFFFF) << 3;
      var length = DataLength(format, width, height);
      if (width > MaxDimension || height > MaxDimension)
        throw new InvalidDataException($"NSBTX texture \"{textureEntries[i].Name}\" is {width}x{height}, beyond {MaxDimension}.");

      byte[] texels, slots = [];
      if (format == NitroTextureFormat.Compressed4x4) {
        if (offset + (long)length > compressedBlock.Length || offset / 2 + (long)length / 2 > compressedInfoBlock.Length)
          throw new InvalidDataException($"NSBTX compressed texture \"{textureEntries[i].Name}\" lies outside its blocks.");
        texels = compressedBlock.Slice((int)offset, length).ToArray();
        slots = compressedInfoBlock.Slice((int)offset / 2, length / 2).ToArray();
      } else {
        if (offset + (long)length > textureBlock.Length)
          throw new InvalidDataException($"NSBTX texture \"{textureEntries[i].Name}\" lies outside the texture data block.");
        texels = textureBlock.Slice((int)offset, length).ToArray();
      }

      textures[i] = new() {
        Name = textureEntries[i].Name,
        Format = format,
        Width = width,
        Height = height,
        Color0Transparent = ((parameters >> 29) & 1) != 0,
        RepeatFlags = (byte)((parameters >> 16) & 0xF),
        CoordinateTransform = (byte)(parameters >> 30),
        Extra = BinaryPrimitives.ReadUInt32LittleEndian(textureEntries[i].Datum.AsSpan(4)),
        Data = texels,
        PaletteIndexData = slots,
      };
    }

    var palettes = new NsbtxPalette[paletteEntries.Length];
    for (var i = 0; i < palettes.Length; ++i)
      palettes[i] = new() {
        Name = paletteEntries[i].Name,
        Offset = BinaryPrimitives.ReadUInt16LittleEndian(paletteEntries[i].Datum) << 3,
        Flags = BinaryPrimitives.ReadUInt16LittleEndian(paletteEntries[i].Datum.AsSpan(2)),
      };

    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]),
      Textures = textures,
      Palettes = palettes,
      PaletteData = paletteBlock.ToArray(),
    };
  }

  // --------------------------------------------------------------------------------------------
  // Decoding
  // --------------------------------------------------------------------------------------------

  /// <summary>The palette for a texture: the only one, then the same name, then the name with "_pl", "_p" or "_" added.</summary>
  /// <returns>The palette's index, or -1 for a direct-colour texture or when nothing matches.</returns>
  public static int FindPalette(NsbtxFile file, int textureIndex) {
    ArgumentNullException.ThrowIfNull(file);
    var texture = file.Textures[textureIndex];
    if (texture.Format is NitroTextureFormat.Direct or NitroTextureFormat.None || file.Palettes.Count == 0)
      return -1;
    if (file.Palettes.Count == 1)
      return 0;

    foreach (var suffix in (string[])["", "_pl", "_p", "_"]) {
      var name = texture.Name + suffix;
      if (name.Length > NameSize)
        name = name[..NameSize];
      for (var i = 0; i < file.Palettes.Count; ++i)
        if (string.Equals(file.Palettes[i].Name, name, StringComparison.OrdinalIgnoreCase))
          return i;
    }

    return -1;
  }

  public static int ImageCount(NsbtxFile file) => file.Textures.Count;

  /// <summary>Decodes a texture with the palette <see cref="FindPalette"/> pairs it with.</summary>
  public static RawImage ToRawImage(NsbtxFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if ((uint)index >= (uint)file.Textures.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var palette = FindPalette(file, index);
    if (palette < 0 && file.Textures[index].Format is not NitroTextureFormat.Direct)
      throw new InvalidDataException($"NSBTX texture \"{file.Textures[index].Name}\" has no palette that can be paired with it.");

    return ToRawImage(file, index, palette);
  }

  /// <summary>Decodes a texture with an explicitly chosen palette (ignored by direct-colour textures).</summary>
  public static RawImage ToRawImage(NsbtxFile file, int textureIndex, int paletteIndex) {
    ArgumentNullException.ThrowIfNull(file);
    var texture = file.Textures[textureIndex];
    if (texture.Format == NitroTextureFormat.None)
      throw new InvalidDataException($"NSBTX texture \"{texture.Name}\" has format 0 (no texture).");

    var colours = file.PaletteData.AsSpan();
    if (texture.Format != NitroTextureFormat.Direct) {
      if ((uint)paletteIndex >= (uint)file.Palettes.Count)
        throw new ArgumentOutOfRangeException(nameof(paletteIndex));
      var offset = file.Palettes[paletteIndex].Offset;
      colours = offset <= colours.Length ? colours[offset..] : [];
    }

    return new() {
      Width = texture.Width,
      Height = texture.Height,
      Format = PixelFormat.Rgba32,
      PixelData = _Decode(texture, colours),
    };
  }

  public static RawImage ToRawImage(NsbtxFile file) => ToRawImage(file, 0);

  private static byte[] _Decode(NsbtxTexture texture, ReadOnlySpan<byte> palette) {
    var (width, height) = (texture.Width, texture.Height);
    if (texture.Data.Length < texture.DataLength)
      throw new InvalidDataException($"NSBTX texture \"{texture.Name}\" holds fewer texel bytes than its format needs.");

    var output = new byte[width * height * 4];
    var data = texture.Data;
    var transparent0 = texture.Color0Transparent;
    for (var n = 0; n < width * height; ++n) {
      var pixel = output.AsSpan(n * 4, 4);
      switch (texture.Format) {
        case NitroTextureFormat.A3I5: {
          var a3 = data[n] >> 5;
          _Colour(pixel, palette, data[n] & 0x1F, (a3 << 2) | (a3 >> 1));
          break;
        }
        case NitroTextureFormat.Palette4: {
          var index = (data[n >> 2] >> ((n & 3) * 2)) & 3;
          _Colour(pixel, palette, index, index == 0 && transparent0 ? 0 : 31);
          break;
        }
        case NitroTextureFormat.Palette16: {
          var index = (data[n >> 1] >> ((n & 1) * 4)) & 0xF;
          _Colour(pixel, palette, index, index == 0 && transparent0 ? 0 : 31);
          break;
        }
        case NitroTextureFormat.Palette256:
          _Colour(pixel, palette, data[n], data[n] == 0 && transparent0 ? 0 : 31);
          break;
        case NitroTextureFormat.A5I3:
          _Colour(pixel, palette, data[n] & 7, data[n] >> 3);
          break;
        case NitroTextureFormat.Direct: {
          var texel = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(n * 2));
          _Rgb555(pixel, texel, (texel >> 15) != 0 ? 31 : 0);
          break;
        }
        case NitroTextureFormat.Compressed4x4:
          _Compressed(pixel, texture, palette, n % width, n / width);
          break;
      }
    }

    return output;
  }

  private static void _Compressed(Span<byte> pixel, NsbtxTexture texture, ReadOnlySpan<byte> palette, int x, int y) {
    var block = texture.Width / 4 * (y / 4) + x / 4;
    if (block * 2 + 2 > texture.PaletteIndexData.Length)
      throw new InvalidDataException($"NSBTX compressed texture \"{texture.Name}\" lacks palette slots for its blocks.");

    var word = BinaryPrimitives.ReadUInt32LittleEndian(texture.Data.AsSpan(block * 4));
    var slot = BinaryPrimitives.ReadUInt16LittleEndian(texture.PaletteIndexData.AsSpan(block * 2));
    var texel = (int)(word >> (2 * (4 * (y % 4) + x % 4))) & 3;
    var mode = slot >> 14;
    // The slot addresses the palette in 4-byte steps, that is two colours.
    var base_ = (slot & 0x3FFF) << 1;

    Span<byte> c0 = stackalloc byte[4];
    Span<byte> c1 = stackalloc byte[4];
    switch ((mode, texel)) {
      case (_, 0):
        _Colour(pixel, palette, base_, 31);
        break;
      case (_, 1):
        _Colour(pixel, palette, base_ + 1, 31);
        break;
      case (0 or 2, 2):
        _Colour(pixel, palette, base_ + 2, 31);
        break;
      case (2, 3):
        _Colour(pixel, palette, base_ + 3, 31);
        break;
      case (0 or 1, 3):
        pixel.Clear();
        break;
      case (1, 2):
        _Colour(c0, palette, base_, 31);
        _Colour(c1, palette, base_ + 1, 31);
        for (var i = 0; i < 4; ++i)
          pixel[i] = (byte)((c0[i] + c1[i]) / 2);
        break;
      default: // mode 3, texels 2 and 3: 5:3 and 3:5 blends of the two colours
        _Colour(c0, palette, base_, 31);
        _Colour(c1, palette, base_ + 1, 31);
        for (var i = 0; i < 4; ++i)
          pixel[i] = texel == 2 ? (byte)((3 * c1[i] + 5 * c0[i]) / 8) : (byte)((3 * c0[i] + 5 * c1[i]) / 8);
        break;
    }
  }

  private static void _Colour(Span<byte> pixel, ReadOnlySpan<byte> palette, int index, int alpha5) {
    // Colours past the palette data read as zero, as apicula does.
    var colour = index * 2 + 2 <= palette.Length ? BinaryPrimitives.ReadUInt16LittleEndian(palette[(index * 2)..]) : (ushort)0;
    _Rgb555(pixel, colour, alpha5);
  }

  private static void _Rgb555(Span<byte> pixel, int colour, int alpha5) {
    pixel[0] = _Expand5(colour);
    pixel[1] = _Expand5(colour >> 5);
    pixel[2] = _Expand5(colour >> 10);
    pixel[3] = _Expand5(alpha5);
  }

  private static byte _Expand5(int value) {
    value &= 0x1F;
    return (byte)((value << 3) | (value >> 2));
  }

  // --------------------------------------------------------------------------------------------
  // Writing
  // --------------------------------------------------------------------------------------------

  public static byte[] ToBytes(NsbtxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Textures.Count > 255 || file.Palettes.Count > 255)
      throw new InvalidOperationException("A TEX0 dictionary holds at most 255 entries.");

    using var texels = new MemoryStream();
    using var compressed = new MemoryStream();
    using var slots = new MemoryStream();
    var textureOffsets = new int[file.Textures.Count];
    for (var i = 0; i < file.Textures.Count; ++i) {
      var texture = file.Textures[i];
      _Validate(texture);
      if (texture.Format == NitroTextureFormat.Compressed4x4) {
        textureOffsets[i] = (int)compressed.Length;
        compressed.Write(texture.Data, 0, texture.DataLength);
        slots.Write(texture.PaletteIndexData, 0, texture.DataLength / 2);
        _Pad(compressed, 8);
        _Pad(slots, 4);
      } else {
        textureOffsets[i] = (int)texels.Length;
        texels.Write(texture.Data, 0, texture.DataLength);
        _Pad(texels, 8);
      }
    }

    foreach (var palette in file.Palettes)
      if (palette.Offset % 8 != 0 || palette.Offset > file.PaletteData.Length)
        throw new InvalidOperationException($"NSBTX palette \"{palette.Name}\" starts at {palette.Offset}, not a multiple of 8 inside the palette data.");

    var textureInfoSize = _InfoSize(file.Textures.Count, 8);
    var paletteInfoSize = _InfoSize(file.Palettes.Count, 4);
    var textureInfoAt = Tex0HeaderSize;
    var paletteInfoAt = textureInfoAt + textureInfoSize;
    var texelsAt = _Align(paletteInfoAt + paletteInfoSize, 8);
    var compressedAt = texelsAt + (int)texels.Length;
    var slotsAt = compressedAt + (int)compressed.Length;
    var paletteAt = _Align(slotsAt + (int)slots.Length, 8);
    var paletteLength = _Align(file.PaletteData.Length, 8);
    var tex0Length = paletteAt + paletteLength;
    if (texels.Length >> 3 > ushort.MaxValue || compressed.Length >> 3 > ushort.MaxValue || paletteLength >> 3 > ushort.MaxValue)
      throw new InvalidOperationException("NSBTX data blocks are too large for their 16-bit lengths.");

    const int tex0At = ContainerHeaderSize + 4;
    var output = new byte[tex0At + tex0Length];
    var span = output.AsSpan();
    "BTX0"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 0xFEFF);
    BinaryPrimitives.WriteUInt16LittleEndian(span[6..], file.Version);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)output.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x0C..], ContainerHeaderSize);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x0E..], 1);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x10..], tex0At);

    var tex0 = span[tex0At..];
    "TEX0"u8.CopyTo(tex0);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x04..], (uint)tex0Length);
    BinaryPrimitives.WriteUInt16LittleEndian(tex0[0x0C..], (ushort)(texels.Length >> 3));
    BinaryPrimitives.WriteUInt16LittleEndian(tex0[0x0E..], (ushort)textureInfoAt);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x14..], (uint)texelsAt);
    BinaryPrimitives.WriteUInt16LittleEndian(tex0[0x1C..], (ushort)(compressed.Length >> 3));
    BinaryPrimitives.WriteUInt16LittleEndian(tex0[0x1E..], (ushort)textureInfoAt);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x24..], (uint)compressedAt);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x28..], (uint)slotsAt);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x30..], (uint)(paletteLength >> 3));
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x34..], (uint)paletteInfoAt);
    BinaryPrimitives.WriteUInt32LittleEndian(tex0[0x38..], (uint)paletteAt);

    var textureData = new byte[file.Textures.Count][];
    for (var i = 0; i < file.Textures.Count; ++i) {
      var texture = file.Textures[i];
      var parameters = (uint)(textureOffsets[i] >> 3)
        | (uint)(texture.RepeatFlags & 0xF) << 16
        | (uint)_Log2(texture.Width >> 3) << 20
        | (uint)_Log2(texture.Height >> 3) << 23
        | (uint)texture.Format << 26
        | (texture.Color0Transparent ? 1u << 29 : 0)
        | (uint)(texture.CoordinateTransform & 3) << 30;
      textureData[i] = new byte[8];
      BinaryPrimitives.WriteUInt32LittleEndian(textureData[i], parameters);
      BinaryPrimitives.WriteUInt32LittleEndian(textureData[i].AsSpan(4), texture.Extra);
    }

    var paletteData = new byte[file.Palettes.Count][];
    for (var i = 0; i < file.Palettes.Count; ++i) {
      paletteData[i] = new byte[4];
      BinaryPrimitives.WriteUInt16LittleEndian(paletteData[i], (ushort)(file.Palettes[i].Offset >> 3));
      BinaryPrimitives.WriteUInt16LittleEndian(paletteData[i].AsSpan(2), file.Palettes[i].Flags);
    }

    _WriteInfo(tex0[textureInfoAt..], 8, textureData, [.. _Names(file.Textures)]);
    _WriteInfo(tex0[paletteInfoAt..], 4, paletteData, [.. _Names(file.Palettes)]);
    texels.ToArray().CopyTo(tex0[texelsAt..]);
    compressed.ToArray().CopyTo(tex0[compressedAt..]);
    slots.ToArray().CopyTo(tex0[slotsAt..]);
    file.PaletteData.CopyTo(tex0[paletteAt..]);
    return output;
  }

  private static IEnumerable<string> _Names(IReadOnlyList<NsbtxTexture> textures) {
    foreach (var texture in textures)
      yield return texture.Name;
  }

  private static IEnumerable<string> _Names(IReadOnlyList<NsbtxPalette> palettes) {
    foreach (var palette in palettes)
      yield return palette.Name;
  }

  private static void _Validate(NsbtxTexture texture) {
    if (texture.Format is NitroTextureFormat.None or > NitroTextureFormat.Direct)
      throw new InvalidOperationException($"NSBTX texture \"{texture.Name}\" has no texture format.");
    if (!_IsSide(texture.Width) || !_IsSide(texture.Height))
      throw new InvalidOperationException($"NSBTX texture \"{texture.Name}\" is {texture.Width}x{texture.Height}; sides are 8 << n up to {MaxDimension}.");
    if (texture.Data.Length < texture.DataLength
        || (texture.Format == NitroTextureFormat.Compressed4x4 && texture.PaletteIndexData.Length < texture.DataLength / 2))
      throw new InvalidOperationException($"NSBTX texture \"{texture.Name}\" holds fewer texel bytes than its format needs.");
    if (Encoding.ASCII.GetByteCount(texture.Name) > NameSize)
      throw new InvalidOperationException($"NSBTX name \"{texture.Name}\" is longer than {NameSize} characters.");
  }

  private static int _InfoSize(int count, int datumSize) => 4 + 8 + count * 4 + 4 + count * datumSize + count * NameSize;

  private static void _WriteInfo(Span<byte> target, int datumSize, byte[][] data, string[] names) {
    var count = data.Length;
    target[0] = 0;
    target[1] = (byte)count;
    BinaryPrimitives.WriteUInt16LittleEndian(target[2..], (ushort)_InfoSize(count, datumSize));
    // The lookup block's per-entry words are the SDK's name search tree, left zero here.
    BinaryPrimitives.WriteUInt16LittleEndian(target[4..], 8);
    BinaryPrimitives.WriteUInt16LittleEndian(target[6..], (ushort)(8 + count * 4));
    BinaryPrimitives.WriteUInt32LittleEndian(target[8..], InfoConstant);
    var at = 12 + count * 4;
    BinaryPrimitives.WriteUInt16LittleEndian(target[at..], (ushort)datumSize);
    BinaryPrimitives.WriteUInt16LittleEndian(target[(at + 2)..], (ushort)(4 + count * datumSize));
    at += 4;
    foreach (var datum in data) {
      datum.CopyTo(target[at..]);
      at += datum.Length;
    }

    foreach (var name in names) {
      var bytes = Encoding.ASCII.GetBytes(name);
      if (bytes.Length > NameSize)
        throw new InvalidOperationException($"NSBTX name \"{name}\" is longer than {NameSize} characters.");
      bytes.CopyTo(target[at..]);
      at += NameSize;
    }
  }

  private static void _Pad(MemoryStream stream, int alignment) {
    while (stream.Length % alignment != 0)
      stream.WriteByte(0);
  }

  private static int _Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

  private static int _Log2(int value) {
    var log = 0;
    while ((1 << log) < value)
      ++log;

    return log;
  }

  /// <summary>Encodes a picture losslessly where the DS formats allow, choosing the smallest fitting format.</summary>
  /// <remarks>
  /// Colours are reduced to BGR555 first. Opaque pictures (and ones whose alpha is only 0 or 255) use a
  /// 4-, 16- or 256-colour palette with colour 0 transparent when needed, translucent ones A5I3 or A3I5
  /// when their colours fit; anything else is stored as direct colour, where alpha is a single bit.
  /// Sides must be 8 &lt;&lt; n up to 1024.
  /// </remarks>
  public static NsbtxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (!_IsSide(image.Width) || !_IsSide(image.Height))
      throw new ArgumentException($"NSBTX textures need sides of 8 << n up to {MaxDimension}, not {image.Width}x{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var count = image.Width * image.Height;
    var colours = new ushort[count];
    var alphas = new byte[count];
    var translucent = false;
    var transparent = false;
    for (var i = 0; i < count; ++i) {
      colours[i] = (ushort)(_Quantize5(rgba[i * 4]) | _Quantize5(rgba[i * 4 + 1]) << 5 | _Quantize5(rgba[i * 4 + 2]) << 10);
      alphas[i] = rgba[i * 4 + 3];
      transparent |= alphas[i] == 0;
      translucent |= alphas[i] is not (0 or 0xFF);
    }

    NsbtxTexture texture;
    byte[] palette = [];
    if (translucent && _BuildPalette(colours, alphas, 8, false) is { } small)
      (texture, palette) = (_Indexed(image, NitroTextureFormat.A5I3, small.Indices, i => (byte)(small.Indices[i] | _Quantize5(alphas[i]) << 3)), small.Palette);
    else if (translucent && _BuildPalette(colours, alphas, 32, false) is { } medium)
      (texture, palette) = (_Indexed(image, NitroTextureFormat.A3I5, medium.Indices, i => (byte)(medium.Indices[i] | ((alphas[i] * 7 + 127) / 255) << 5)), medium.Palette);
    else if (!translucent && _BuildPalette(colours, alphas, 256, transparent) is { } table) {
      var format = table.Palette.Length <= 8 ? NitroTextureFormat.Palette4 : table.Palette.Length <= 32 ? NitroTextureFormat.Palette16 : NitroTextureFormat.Palette256;
      texture = _Packed(image, format, table.Indices) with { Color0Transparent = transparent };
      palette = table.Palette;
    } else {
      var data = new byte[count * 2];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)(colours[i] | (alphas[i] >= 0x80 ? 0x8000 : 0)));
      texture = new() { Name = "texture", Format = NitroTextureFormat.Direct, Width = image.Width, Height = image.Height, Data = data };
    }

    texture = texture with { Extra = (uint)(image.Width & 0x7FF) | (uint)(image.Height & 0x7FF) << 11 | 0x80000000u };
    if (palette.Length == 0)
      return new() { Textures = [texture] };

    var padded = new byte[_Align(palette.Length, 8)];
    palette.CopyTo(padded, 0);
    return new() {
      Textures = [texture],
      Palettes = [new() { Name = "texture_pl", Offset = 0, Flags = (ushort)(texture.Format == NitroTextureFormat.Palette4 ? 1 : 0) }],
      PaletteData = padded,
    };
  }

  private static int _Quantize5(int value) => (value * 31 + 127) / 255;

  private sealed record _Table(byte[] Palette, byte[] Indices);

  /// <summary>Distinct BGR555 colours, with index 0 kept for transparent texels when <paramref name="reserveTransparent"/>.</summary>
  private static _Table? _BuildPalette(ushort[] colours, byte[] alphas, int limit, bool reserveTransparent) {
    var map = new Dictionary<ushort, byte>();
    var order = new List<ushort>();
    if (reserveTransparent)
      order.Add(0);

    var indices = new byte[colours.Length];
    for (var i = 0; i < colours.Length; ++i) {
      if (reserveTransparent && alphas[i] == 0)
        continue;
      if (!map.TryGetValue(colours[i], out var index)) {
        if (order.Count == limit)
          return null;
        index = (byte)order.Count;
        map.Add(colours[i], index);
        order.Add(colours[i]);
      }

      indices[i] = index;
    }

    var palette = new byte[order.Count * 2];
    for (var i = 0; i < order.Count; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(i * 2), order[i]);

    return new(palette, indices);
  }

  private static NsbtxTexture _Indexed(RawImage image, NitroTextureFormat format, byte[] indices, Func<int, byte> texel) {
    var data = new byte[indices.Length];
    for (var i = 0; i < data.Length; ++i)
      data[i] = texel(i);

    return new() { Name = "texture", Format = format, Width = image.Width, Height = image.Height, Data = data };
  }

  private static NsbtxTexture _Packed(RawImage image, NitroTextureFormat format, byte[] indices) {
    var bits = format switch { NitroTextureFormat.Palette4 => 2, NitroTextureFormat.Palette16 => 4, _ => 8 };
    var data = new byte[indices.Length * bits / 8];
    for (var i = 0; i < indices.Length; ++i)
      data[i * bits / 8] |= (byte)(indices[i] << (i * bits % 8));

    return new() { Name = "texture", Format = format, Width = image.Width, Height = image.Height, Data = data };
  }
}
