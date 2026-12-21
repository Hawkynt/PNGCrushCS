using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tex0;

/// <summary>A Nintendo Wii NW4R texture (TEX0 subfile of a BRRES archive, also exported as .brtex).</summary>
/// <remarks>
/// Big-endian throughout. The texels are any GX format, decoded by the shared
/// <see cref="GxTextureCodec"/>. An indexed texture keeps its palette in a PLT0 subfile of the same
/// name; read by path, a <c>.plt0</c> beside the file is used. See SPEC.md.
/// </remarks>
[FormatMimeType("image/x-nintendo-tex0")]
public readonly record struct Tex0File
  : IImageFormatReader<Tex0File>, IImageToRawImage<Tex0File>, IImageFromRawImage<Tex0File>, IImageFormatWriter<Tex0File>, IImageInfoReader<Tex0File> {

  /// <summary>Size of the subfile header and the TEX0 header, padded; the texels follow.</summary>
  public const int HeaderSize = 0x40;

  /// <summary>Flag bit 0: the texture is colour-indexed.</summary>
  public const uint IndexedFlag = 1;

  static string IImageFormatMetadata<Tex0File>.PrimaryExtension => ".tex0";
  static string[] IImageFormatMetadata<Tex0File>.FileExtensions => [".tex0", ".brtex"];
  static Tex0File IImageFormatReader<Tex0File>.FromSpan(ReadOnlySpan<byte> data) => Tex0Reader.FromSpan(data);
  static Tex0File IImageFormatReader<Tex0File>.FromFile(FileInfo file) => Tex0Reader.FromFile(file);
  static byte[] IImageFormatWriter<Tex0File>.ToBytes(Tex0File file) => Tex0Writer.ToBytes(file);

  /// <summary>Writes the palette of an indexed texture beside the file as a <c>.plt0</c> of the same name.</summary>
  static void IImageFormatWriter<Tex0File>.WriteCompanions(Tex0File file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.PaletteData is { Length: > 0 } palette && GxTextureCodec.PaletteEntries(file.Format) > 0)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".plt0"), Plt0.ToBytes(file.PaletteFormat, palette, file.Name ?? Path.GetFileNameWithoutExtension(target.Name)));
  }

  /// <summary>Claims <c>TEX0</c> followed by version 1 or 3, the two that share this layout.</summary>
  static bool? IImageFormatMetadata<Tex0File>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header.StartsWith("TEX0"u8) && BinaryPrimitives.ReadUInt32BigEndian(header[8..]) is 1 or 3 ? true : null;

  /// <summary>The subfile version: 1 or 3.</summary>
  public uint Version { get; init; }

  /// <summary>Offset of the enclosing BRRES archive, relative to the subfile (negative inside one, nought when exported).</summary>
  public int BrresOffset { get; init; }

  /// <summary>The subfile name, or <c>null</c> when its string lies outside the file.</summary>
  public string? Name { get; init; }

  /// <summary>The flags; bit 0 marks a colour-indexed texture.</summary>
  public uint Flags { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The GX texture format.</summary>
  public GxTextureFormat Format { get; init; }

  /// <summary>The image count as stored, the full-size level included.</summary>
  public uint ImageCount { get; init; }

  /// <summary>The smallest LOD used; always nought in known files.</summary>
  public float MinLod { get; init; }

  /// <summary>The largest LOD used.</summary>
  public float MaxLod { get; init; }

  /// <summary>The unused offset of the intermediate file's path (word 0x34).</summary>
  public uint PathOffset { get; init; }

  /// <summary>The first level, encoded as stored.</summary>
  public byte[] TextureData { get; init; }

  /// <summary>The smaller levels, encoded as stored, largest first.</summary>
  public byte[][] MipMaps { get; init; }

  /// <summary>The palette format from the PLT0 subfile; meaningful when <see cref="PaletteData"/> is set.</summary>
  public GxPaletteFormat PaletteFormat { get; init; }

  /// <summary>The palette entries from the PLT0 subfile, two bytes each, or <c>null</c> when none was found.</summary>
  public byte[]? PaletteData { get; init; }

  /// <summary>Reads width, height and format from the header alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!Tex0Reader.TryReadHeader(header, out var format, out var width, out var height, out _))
      return null;

    return new(width, height, GxTextureCodec.BlockShape(format).Bits, $"GX {format}", format == GxTextureFormat.Cmpr ? "CMPR" : null);
  }

  /// <summary>Decodes the first level to RGBA.</summary>
  /// <remarks>An indexed texture whose PLT0 palette was not found is drawn with a grey ramp.</remarks>
  public static RawImage ToRawImage(Tex0File file) {
    var palette = GxTextureCodec.BuildPalette(file.Format, file.PaletteFormat, file.PaletteData, file.PaletteData == null);
    var rgba = new byte[checked(file.Width * file.Height * 4)];
    GxTextureCodec.Decode(file.Format, file.TextureData, file.Width, file.Height, rgba, palette);
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Builds a version 3 texture holding the picture losslessly in RGBA8, without smaller levels.</summary>
  public static Tex0File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > Tex0Reader.MaxDimension || image.Height is <= 0 or > Tex0Reader.MaxDimension)
      throw new ArgumentException($"A TEX0 texture of {image.Width}x{image.Height} cannot be stored; sides run from 1 to {Tex0Reader.MaxDimension}.", nameof(image));

    var data = new byte[GxTextureCodec.GetDataSize(GxTextureFormat.Rgba8, image.Width, image.Height)];
    GxTextureCodec.Encode(GxTextureFormat.Rgba8, image.ToRgba32(), image.Width, image.Height, data);
    return new() {
      Version = 3,
      Name = "texture",
      Width = image.Width,
      Height = image.Height,
      Format = GxTextureFormat.Rgba8,
      ImageCount = 1,
      TextureData = data,
      MipMaps = [],
    };
  }
}
