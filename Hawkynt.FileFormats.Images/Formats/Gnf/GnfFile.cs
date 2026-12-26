using System;
using System.Buffers.Binary;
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

  /// <summary>Counts every picture: each mip level of each slice (array slice, cube face or depth slice) of each texture whose bytes are stored.</summary>
  /// <remarks>The first picture of every texture always counts, so a short texture reports why when decoded.</remarks>
  public static int ImageCount(GnfFile file) {
    var count = 0;
    foreach (var texture in file.Textures ?? [])
      count += _Pictures(texture).Count;
    return count;
  }

  public static RawImage ToRawImage(GnfFile file) => ToRawImage(file, 0);

  /// <summary>
  /// Decodes picture <paramref name="index"/>: textures in file order, inside each its levels from
  /// the largest, inside each level its slices (array slices, cube faces +X −X +Y −Y +Z −Z per cube, or depth slices).
  /// </summary>
  public static RawImage ToRawImage(GnfFile file, int index) {
    if (file.Textures is not { Count: > 0 })
      throw new InvalidOperationException("The GNF file holds no texture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);

    foreach (var texture in file.Textures) {
      var pictures = _Pictures(texture);
      if (index < pictures.Count) {
        var (level, slice) = pictures[index];
        return Decode(texture, level, slice);
      }

      index -= pictures.Count;
    }

    throw new ArgumentOutOfRangeException(nameof(index), "The GNF file holds fewer pictures.");
  }

  /// <summary>The (level, slice) pairs of a texture whose bytes lie in its stored data.</summary>
  private static List<(int Level, int Slice)> _Pictures(GnfTexture texture) {
    var result = new List<(int, int)> { (0, 0) };
    if (!_TryLayout(texture, out var levels))
      return result;

    for (var level = 0; level < levels.Length; ++level) {
      if (levels[level].Offset + levels[level].Size > texture.Data.Length)
        break;

      var slices = texture.IsVolume ? Math.Max(1, texture.Depth >> level) : texture.SliceCount;
      for (var slice = level == 0 ? 1 : 0; slice < slices; ++slice)
        result.Add((level, slice));
    }

    return result;
  }

  private static bool _TryLayout(GnfTexture texture, out GnfTiling.Level[] levels) {
    levels = [];
    var bits = _BitsPerElement(texture.DataFormat);
    if (bits == 0 || texture.TileMode is < 0 or >= 32 || texture.ResourceType is 14 or 15)
      return false;

    if (!GnfTiling.TryMode(texture.TileMode, out var mode))
      return false;

    levels = _Levels(texture, mode, bits);
    return true;
  }

  private static GnfTiling.Level[] _Levels(GnfTexture texture, GnfTiling.TileMode mode, int bits) {
    var layers = texture.IsVolume ? 1 : texture.SliceCount;
    if (texture.Pow2Pad)
      layers = TextureSwizzle.NextPowerOfTwo(layers);
    return GnfTiling.Levels(mode, bits, _IsBlock(texture.DataFormat), texture.Pitch, texture.Height,
      texture.IsVolume ? texture.Depth : 1, layers, texture.LevelCount, texture.Pow2Pad);
  }

  /// <summary>Wraps any picture as one linear-aligned 8_8_8_8 UNORM texture, pitch padded as addrlib pads it: lossless.</summary>
  public static GnfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 16384 || image.Height is <= 0 or > 16384)
      throw new ArgumentException($"A GCN texture is 1 to 16384 texels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var level = GnfTiling.Levels(GnfTiling.Mode(TileDisplayLinearAligned), 32, false, image.Width, image.Height, 1, 1, 1, false)[0];
    var pitch = level.Pitch;
    var data = new byte[level.Size];
    for (var y = 0; y < image.Height; ++y)
      rgba.AsSpan(y * image.Width * 4, image.Width * 4).CopyTo(data.AsSpan(y * pitch * 4));

    var descriptor = GnfTexture.Build(Format8_8_8_8, NumberUnorm, image.Width, image.Height, pitch, TileDisplayLinearAligned,
      [4, 5, 6, 7], (uint)data.Length);
    return new() { Version = 2, Alignment = 8, Textures = [new GnfTexture { Descriptor = descriptor, Data = data }], UserData = [] };
  }

  /// <summary>Bits per element: per texel for plain formats, per 4×4 block for BC formats; 0 for formats not decoded here.</summary>
  private static int _BitsPerElement(int format) => format switch {
    FormatBc1 or FormatBc4 => 64,
    FormatBc2 or FormatBc3 or FormatBc5 or FormatBc6 or FormatBc7 => 128,
    _ => GnfPixels.Fields(format) is { Length: > 0 } fields ? GnfPixels.Bits(format, fields) : 0,
  };

  private static int _BitsPerTexel(int format) => _IsBlock(format) ? _BitsPerElement(format) / 16 : _BitsPerElement(format);

  private static bool _IsBlock(int format) => format is >= FormatBc1 and <= FormatBc7;

  /// <summary>Decodes the first level and slice of one texture.</summary>
  internal static RawImage Decode(GnfTexture texture) => Decode(texture, 0, 0);

  /// <summary>
  /// Decodes one level of one slice: RGBA32 for formats of up to eight bits per field in UNORM/SRGB,
  /// RGBA64 for 16-bit UNORM, half-float RGB for BC6, 32-bit float RGBA for every other number format.
  /// </summary>
  internal static RawImage Decode(GnfTexture texture, int level, int slice) {
    var format = texture.DataFormat;
    var bits = _BitsPerElement(format);
    if (bits == 0)
      throw new NotSupportedException($"GNF data format {format} is not decoded (depth, FMASK, subsampled GB_GR/BG_RG and 1-bit formats are refused).");
    if (texture.ResourceType is 14 or 15)
      throw new NotSupportedException("Multisampled GNF textures (2D MSAA) are not decoded.");

    var number = texture.NumberFormat;
    var isBlock = _IsBlock(format);
    var target = isBlock ? _BlockTarget(format, number) : GnfPixels.Target(format, number);
    var mode = GnfTiling.Mode(texture.TileMode);
    if (bits == 96 && mode.Layout is not (GnfTiling.Layout.LinearAligned or GnfTiling.Layout.LinearGeneral))
      throw new NotSupportedException("Tiled 96-bit GNF textures (32_32_32) are not decoded; addrlib stores them as three 32-bit elements.");

    var levels = _Levels(texture, mode, bits);
    ArgumentOutOfRangeException.ThrowIfNegative(level);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, levels.Length);
    ArgumentOutOfRangeException.ThrowIfNegative(slice);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slice, levels[level].Slices);

    var width = Math.Max(1, texture.Width >> level);
    var height = Math.Max(1, texture.Height >> level);
    var block = isBlock ? 4 : 1;
    int columns = (width + block - 1) / block, rows = (height + block - 1) / block;
    var info = levels[level];
    if (info.Pitch < columns)
      throw new InvalidDataException($"The GNF pitch {texture.Pitch} is narrower than the width {texture.Width}.");

    var elementSize = bits / 8;
    if ((long)columns * rows * elementSize > texture.Data.Length - Math.Min(info.Offset, texture.Data.Length))
      throw new InvalidDataException($"The GNF texture claims {width}×{height} texels at level {level} but stores only {texture.Data.Length} bytes.");

    var pixelSize = target switch { PixelFormat.RgbF16 => 6, PixelFormat.Rgba64 => 8, PixelFormat.RgbaF32 => 16, _ => 4 };
    var output = new byte[width * height * pixelSize];
    Span<byte> decoded = stackalloc byte[16 * 6];
    Span<float> xyzw = stackalloc float[4];
    for (var ey = 0; ey < rows; ++ey)
    for (var ex = 0; ex < columns; ++ex) {
      var at = info.Offset + GnfTiling.Offset(mode, info, bits, ex, ey, slice);
      if (at < 0 || at + elementSize > texture.Data.Length)
        throw new InvalidDataException($"GNF element ({ex}, {ey}) of level {level}, slice {slice} lies outside the stored data.");

      var source = texture.Data.AsSpan((int)at, elementSize);
      if (!isBlock) {
        var pixel = output.AsSpan((ey * width + ex) * pixelSize, pixelSize);
        if (target == PixelFormat.Rgba32) {
          GnfPixels.Unorm8(format, source, decoded);
          _Select(texture, decoded[..4], pixel);
        } else {
          GnfPixels.Decode(format, number, source, xyzw);
          _SelectWide(texture, xyzw, pixel, target);
        }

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
        var pixel = output.AsSpan(((ey * 4 + py) * width + ex * 4 + px) * pixelSize, pixelSize);
        var texel = decoded.Slice((py * 4 + px) * pixelSize, pixelSize);
        if (target == PixelFormat.RgbF16)
          texel.CopyTo(pixel);
        else
          _Select(texture, texel, pixel);
      }
    }

    return new() { Width = width, Height = height, Format = target, PixelData = output };
  }

  private static PixelFormat _BlockTarget(int format, int number) {
    if (format == FormatBc6)
      return number is NumberFloat or NumberSnorm ? PixelFormat.RgbF16 : throw new NotSupportedException($"GNF number format {number} is not decoded for BC6 (FLOAT and SNORM are).");
    if (number is NumberUnorm or NumberSrgb)
      return PixelFormat.Rgba32;
    throw new NotSupportedException($"GNF number format {number} is not decoded for data format {format} (signed BC4/BC5 are refused; UNORM and SRGB are decoded).");
  }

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

  /// <summary>Routes float components to R, G, B, A and stores them as RGBA64 (big-endian, clamped to 0–1) or RGBA float.</summary>
  private static void _SelectWide(GnfTexture texture, ReadOnlySpan<float> xyzw, Span<byte> pixel, PixelFormat target) {
    for (var channel = 0; channel < 4; ++channel) {
      var value = texture.DstSel(channel) switch {
        1 => 1f,
        var sel and >= 4 => xyzw[sel - 4],
        _ => 0f,
      };
      if (target == PixelFormat.Rgba64)
        BinaryPrimitives.WriteUInt16BigEndian(pixel[(channel * 2)..], (ushort)Math.Round(Math.Clamp(value, 0f, 1f) * 65535f));
      else
        BinaryPrimitives.WriteSingleLittleEndian(pixel[(channel * 4)..], value);
    }
  }
}
