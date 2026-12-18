using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gnf;

/// <summary>A PS4 GNF texture file: a small header, one GCN image descriptor (T#) per texture, then the texture data.</summary>
/// <remarks>Header and descriptor fields after Scarlet's GNF reader (MIT), tiling after AMD addrlib (MIT); see SPEC.md.</remarks>
[FormatMagicBytes([0x47, 0x4E, 0x46, 0x20])]
public readonly record struct GnfFile :
  IImageFormatReader<GnfFile>, IImageToRawImage<GnfFile>, IImageFromRawImage<GnfFile>, IImageFormatWriter<GnfFile>,
  IMultiImageFileFormat<GnfFile>, IImageInfoReader<GnfFile> {

  static string IImageFormatMetadata<GnfFile>.PrimaryExtension => ".gnf";
  static string[] IImageFormatMetadata<GnfFile>.FileExtensions => [".gnf"];
  static GnfFile IImageFormatReader<GnfFile>.FromSpan(ReadOnlySpan<byte> data) => GnfReader.FromSpan(data);
  static byte[] IImageFormatWriter<GnfFile>.ToBytes(GnfFile file) => GnfWriter.ToBytes(file);

  internal const int Format8 = 1;
  internal const int Format8_8 = 3;
  internal const int Format8_8_8_8 = 10;
  internal const int Format5_6_5 = 16;
  internal const int Format1_5_5_5 = 17;
  internal const int Format4_4_4_4 = 19;
  internal const int FormatBc1 = 35;
  internal const int FormatBc2 = 36;
  internal const int FormatBc3 = 37;
  internal const int FormatBc4 = 38;
  internal const int FormatBc5 = 39;
  internal const int FormatBc6 = 40;
  internal const int FormatBc7 = 41;

  internal const int NumberUnorm = 0;
  internal const int NumberSnorm = 1;
  internal const int NumberFloat = 7;
  internal const int NumberSrgb = 9;

  internal const int TileDepth1DThin = 5;
  internal const int TileDisplayLinearAligned = 8;
  internal const int TileDisplay1DThin = 9;
  internal const int TileThin1DThin = 13;
  internal const int TileDisplayLinearGeneral = 31;

  /// <summary>The header's version byte (2 in every known file).</summary>
  public byte Version { get; init; }

  /// <summary>The header's alignment byte: texture data starts on 2^n-byte boundaries.</summary>
  public byte Alignment { get; init; }

  /// <summary>Every texture in file order.</summary>
  public IReadOnlyList<GnfTexture> Textures { get; init; }

  /// <summary>The header bytes after the descriptors (often a <c>USER</c> block), kept as read.</summary>
  public byte[] UserData { get; init; }

  public int Width => this.Textures is { Count: > 0 } t ? t[0].Width : 0;
  public int Height => this.Textures is { Count: > 0 } t ? t[0].Height : 0;

  public static GnfFile FromSpan(ReadOnlySpan<byte> data) => GnfReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!GnfReader.TryReadFirstDescriptor(header, out var count, out var first))
      return null;

    return new(first.Width, first.Height, _BitsPerTexel(first.DataFormat) is var bits and > 0 ? bits : 32, "RGBA",
      $"format {first.DataFormat}/{first.NumberFormat}, tile mode {first.TileMode}", count);
  }

  public static int ImageCount(GnfFile file) => file.Textures.Count;

  public static RawImage ToRawImage(GnfFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(GnfFile file, int index) {
    if (file.Textures is not { Count: > 0 })
      throw new InvalidOperationException("The GNF file holds no texture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);

    return Decode(file.Textures[index]);
  }

  /// <summary>Wraps any picture as one linear-aligned 8_8_8_8 UNORM texture: lossless.</summary>
  public static GnfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 16384 || image.Height is <= 0 or > 16384)
      throw new ArgumentException($"A GCN texture is 1 to 16384 texels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var pitch = (image.Width + 7) & ~7;
    var data = new byte[pitch * image.Height * 4];
    for (var y = 0; y < image.Height; ++y)
      rgba.AsSpan(y * image.Width * 4, image.Width * 4).CopyTo(data.AsSpan(y * pitch * 4));

    var descriptor = GnfTexture.Build(Format8_8_8_8, NumberUnorm, image.Width, image.Height, pitch, TileDisplayLinearAligned,
      [4, 5, 6, 7], (uint)data.Length);
    return new() { Version = 2, Alignment = 8, Textures = [new GnfTexture { Descriptor = descriptor, Data = data }], UserData = [] };
  }

  /// <summary>Bits per element: per texel for plain formats, per 4×4 block for BC formats; 0 for formats not decoded here.</summary>
  private static int _BitsPerElement(int format) => format switch {
    Format8 => 8,
    Format8_8 or Format5_6_5 or Format1_5_5_5 or Format4_4_4_4 => 16,
    Format8_8_8_8 => 32,
    FormatBc1 or FormatBc4 => 64,
    FormatBc2 or FormatBc3 or FormatBc5 or FormatBc6 or FormatBc7 => 128,
    _ => 0,
  };

  private static int _BitsPerTexel(int format) => _IsBlock(format) ? _BitsPerElement(format) / 16 : _BitsPerElement(format);

  private static bool _IsBlock(int format) => format is >= FormatBc1 and <= FormatBc7;

  /// <summary>Decodes the first level and slice of one texture: RGBA32, or RGB half floats for BC6.</summary>
  internal static RawImage Decode(GnfTexture texture) {
    int width = texture.Width, height = texture.Height;
    var format = texture.DataFormat;
    var bits = _BitsPerElement(format);
    if (bits == 0)
      throw new NotSupportedException($"GNF data format {format} is not decoded (float, 16- and 32-bit-per-channel and depth formats are refused).");

    var number = texture.NumberFormat;
    var acceptable = format == FormatBc6 ? number is NumberFloat or NumberSnorm : number is NumberUnorm or NumberSrgb;
    if (!acceptable)
      throw new NotSupportedException($"GNF number format {number} is not decoded for data format {format}.");

    var block = _IsBlock(format) ? 4 : 1;
    int columns = (width + block - 1) / block, rows = (height + block - 1) / block;
    var pitch = (texture.Pitch + block - 1) / block;
    if (pitch < columns)
      throw new InvalidDataException($"The GNF pitch {texture.Pitch} is narrower than the width {width}.");

    var elementSize = bits / 8;
    var order = _Order(texture.TileMode, pitch, bits);
    if ((long)columns * rows * elementSize > texture.Data.Length)
      throw new InvalidDataException($"The GNF texture claims {width}×{height} texels but stores only {texture.Data.Length} bytes.");

    var isHalf = format == FormatBc6;
    var pixelSize = isHalf ? 6 : 4;
    var output = new byte[width * height * pixelSize];
    Span<byte> decoded = stackalloc byte[16 * 6];
    for (var ey = 0; ey < rows; ++ey)
    for (var ex = 0; ex < columns; ++ex) {
      var at = (long)order(ex, ey) * elementSize;
      if (at < 0 || at + elementSize > texture.Data.Length)
        throw new InvalidDataException($"GNF element ({ex}, {ey}) lies outside the stored data.");

      var source = texture.Data.AsSpan((int)at, elementSize);
      if (block == 1) {
        _Texel(format, source, decoded);
        _Select(texture, decoded[..4], output.AsSpan((ey * width + ex) * 4, 4));
        continue;
      }

      switch (format) {
        case FormatBc1: Bc1Decoder.DecodeBlock(source, decoded); break;
        case FormatBc2: Bc2Decoder.DecodeBlock(source, decoded); break;
        case FormatBc3: Bc3Decoder.DecodeBlock(source, decoded); break;
        case FormatBc4: Bc4Decoder.DecodeBlock(source, decoded); break;
        case FormatBc5: Bc5Decoder.DecodeBlock(source, decoded); break;
        case FormatBc6: Bc6HFloatDecoder.DecodeBlock(source, decoded, number == NumberSnorm); break;
        default: Bc7Decoder.DecodeBlock(source, decoded); break;
      }

      for (var py = 0; py < 4 && ey * 4 + py < height; ++py)
      for (var px = 0; px < 4 && ex * 4 + px < width; ++px) {
        var target = output.AsSpan(((ey * 4 + py) * width + ex * 4 + px) * pixelSize, pixelSize);
        var texel = decoded.Slice((py * 4 + px) * pixelSize, pixelSize);
        if (isHalf)
          texel.CopyTo(target);
        else
          _Select(texture, texel, target);
      }
    }

    return new() { Width = width, Height = height, Format = isHalf ? PixelFormat.RgbF16 : PixelFormat.Rgba32, PixelData = output };
  }

  /// <summary>The storage-index function of a tile mode, for elements in rows of <paramref name="pitch"/>.</summary>
  private static TextureSwizzle.StorageIndex _Order(int tileMode, int pitch, int bits) {
    switch (tileMode) {
      case TileDisplayLinearAligned:
      case TileDisplayLinearGeneral:
        return (x, y) => y * pitch + x;
      case TileDepth1DThin:
      case TileDisplay1DThin:
      case TileThin1DThin: {
        var type = tileMode == TileDisplay1DThin ? TextureSwizzle.GcnMicroTileType.Displayable : TextureSwizzle.GcnMicroTileType.NonDisplayable;
        var aligned = (pitch + TextureSwizzle.GcnMicroTileSize - 1) & ~(TextureSwizzle.GcnMicroTileSize - 1);
        return (x, y) => TextureSwizzle.Gcn1DThinIndex(x, y, aligned, bits, type);
      }
      default:
        throw new NotSupportedException(tileMode is >= 0 and <= 26
          ? $"GNF tile mode {tileMode} is macro-tiled (2D/3D/PRT/thick): its bank and pipe swizzle is not decoded; linear and 1D-thin modes are."
          : $"GNF tile mode {tileMode} is not a PS4 tile mode.");
    }
  }

  /// <summary>Unpacks one plain texel into components X, Y, Z, W (missing ones zero, W one).</summary>
  /// <remarks>Packed formats hold X in the lowest bits; the name lists the fields from the top.</remarks>
  private static void _Texel(int format, ReadOnlySpan<byte> source, Span<byte> xyzw) {
    xyzw[..4].Clear();
    xyzw[3] = 255;
    switch (format) {
      case Format8:
        xyzw[0] = source[0];
        return;
      case Format8_8:
        xyzw[0] = source[0];
        xyzw[1] = source[1];
        return;
      case Format8_8_8_8:
        source[..4].CopyTo(xyzw);
        return;
    }

    var v = source[0] | source[1] << 8;
    switch (format) {
      case Format5_6_5:
        xyzw[0] = _Expand(v & 0x1F, 5);
        xyzw[1] = _Expand(v >> 5 & 0x3F, 6);
        xyzw[2] = _Expand(v >> 11 & 0x1F, 5);
        return;
      case Format1_5_5_5:
        xyzw[0] = _Expand(v & 0x1F, 5);
        xyzw[1] = _Expand(v >> 5 & 0x1F, 5);
        xyzw[2] = _Expand(v >> 10 & 0x1F, 5);
        xyzw[3] = (byte)((v >> 15) * 255);
        return;
      default: // 4_4_4_4
        xyzw[0] = (byte)((v & 0xF) * 17);
        xyzw[1] = (byte)((v >> 4 & 0xF) * 17);
        xyzw[2] = (byte)((v >> 8 & 0xF) * 17);
        xyzw[3] = (byte)((v >> 12 & 0xF) * 17);
        return;
    }
  }

  private static byte _Expand(int value, int bits) => (byte)(value << (8 - bits) | value >> (2 * bits - 8));

  /// <summary>Routes components X–W to R, G, B, A as the descriptor's destination selects say.</summary>
  private static void _Select(GnfTexture texture, ReadOnlySpan<byte> xyzw, Span<byte> rgba) {
    Span<byte> components = stackalloc byte[4];
    xyzw[..4].CopyTo(components);
    for (var channel = 0; channel < 4; ++channel)
      rgba[channel] = texture.DstSel(channel) switch {
        0 => 0,
        1 => 255,
        var sel and >= 4 => components[sel - 4],
        _ => 0,
      };
  }
}
