using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gtf;

/// <summary>A PS3 GTF texture file: a big-endian header, one attribute record per texture, then the textures.</summary>
/// <remarks>
/// The per-texture record embeds PSL1GHT's <c>gcmTexture</c> (MIT); format codes, remap and the
/// RSX swizzle are described in SPEC.md. GTF has no signature, so detection checks the whole
/// header for consistency instead, and runs late so that every format with a signature is asked first.
/// </remarks>
[FormatDetectionPriority(900)]
public readonly record struct GtfFile :
  IImageFormatReader<GtfFile>, IImageToRawImage<GtfFile>, IImageFromRawImage<GtfFile>, IImageFormatWriter<GtfFile>,
  IMultiImageFileFormat<GtfFile>, IImageInfoReader<GtfFile> {

  static string IImageFormatMetadata<GtfFile>.PrimaryExtension => ".gtf";
  static string[] IImageFormatMetadata<GtfFile>.FileExtensions => [".gtf"];
  static GtfFile IImageFormatReader<GtfFile>.FromSpan(ReadOnlySpan<byte> data) => GtfReader.FromSpan(data);
  static byte[] IImageFormatWriter<GtfFile>.ToBytes(GtfFile file) => GtfWriter.ToBytes(file);

  /// <summary>The version word GtfDdsSharp writes, taken as the default.</summary>
  public const uint DefaultVersion = 0x02020000;

  internal const byte FormatB8 = 0x81;
  internal const byte FormatA1R5G5B5 = 0x82;
  internal const byte FormatA4R4G4B4 = 0x83;
  internal const byte FormatR5G6B5 = 0x84;
  internal const byte FormatA8R8G8B8 = 0x85;
  internal const byte FormatDxt1 = 0x86;
  internal const byte FormatDxt23 = 0x87;
  internal const byte FormatDxt45 = 0x88;
  internal const byte FormatR5G5B5A1 = 0x97;
  internal const byte FormatD1R5G5B5 = 0x9D;
  internal const byte FormatD8R8G8B8 = 0x9E;

  /// <summary>The header's version word.</summary>
  public uint Version { get; init; }

  /// <summary>Every texture in file order.</summary>
  public IReadOnlyList<GtfTexture> Textures { get; init; }

  public int Width => this.Textures is { Count: > 0 } t ? t[0].Width : 0;
  public int Height => this.Textures is { Count: > 0 } t ? t[0].Height : 0;

  /// <summary>GTF carries no signature: a match is a header whose every field agrees with the file.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => GtfReader.LooksLikeGtf(header);

  public static GtfFile FromSpan(ReadOnlySpan<byte> data) => GtfReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!GtfReader.LooksLikeGtf(header))
      return null;

    try {
      var file = GtfReader.FromSpan(header);
      var first = file.Textures[0];
      return new(first.Width, first.Height, BitsPerTexel(first.BaseFormat) is var bits and > 0 ? bits : 32, "RGBA",
        $"0x{first.Format:X2} {(first.IsLinear ? "linear" : "swizzled")}", file.Textures.Count);
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(GtfFile file) => file.Textures.Count;

  public static RawImage ToRawImage(GtfFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(GtfFile file, int index) {
    if (file.Textures is not { Count: > 0 })
      throw new InvalidOperationException("The GTF file holds no texture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);

    return Decode(file.Textures[index]);
  }

  /// <summary>Wraps any picture as one linear A8R8G8B8 texture with the identity remap: lossless.</summary>
  public static GtfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 4096 || image.Height is <= 0 or > 4096)
      throw new ArgumentException($"An RSX texture is 1 to 4096 texels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var data = new byte[rgba.Length];
    for (var i = 0; i < rgba.Length; i += 4) {
      data[i] = rgba[i + 3];
      data[i + 1] = rgba[i];
      data[i + 2] = rgba[i + 1];
      data[i + 3] = rgba[i + 2];
    }

    return new() {
      Version = DefaultVersion,
      Textures = [new GtfTexture {
        Format = FormatA8R8G8B8 | GtfTexture.LinearFlag, Width = image.Width, Height = image.Height,
        Pitch = (uint)(image.Width * 4), Data = data,
      }],
    };
  }

  /// <summary>Bits per texel of the base formats decoded here; 0 for any other.</summary>
  internal static int BitsPerTexel(byte baseFormat) => baseFormat switch {
    FormatB8 => 8,
    FormatA1R5G5B5 or FormatA4R4G4B4 or FormatR5G6B5 or FormatR5G5B5A1 or FormatD1R5G5B5 => 16,
    FormatA8R8G8B8 or FormatD8R8G8B8 => 32,
    FormatDxt1 => 4,
    FormatDxt23 or FormatDxt45 => 8,
    _ => 0,
  };

  internal static bool IsDxt(byte baseFormat) => baseFormat is FormatDxt1 or FormatDxt23 or FormatDxt45;

  /// <summary>Decodes the first level, face and slice of one texture to RGBA32.</summary>
  internal static RawImage Decode(GtfTexture texture) {
    int width = texture.Width, height = texture.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"The GTF texture has no area ({width}×{height}).");

    var baseFormat = texture.BaseFormat;
    var bits = BitsPerTexel(baseFormat);
    if (bits == 0)
      throw new NotSupportedException($"GTF format 0x{baseFormat:X2} is not decoded (depth, HILO, float, 16-bit-per-channel and the B8R8_G8R8 packed formats are refused).");
    if (!texture.IsLinear && texture.Dimension == 3 && !IsDxt(baseFormat))
      throw new NotSupportedException("Swizzled volume GTF textures are not decoded.");

    if ((long)width * height * bits / 8 > texture.Data.Length)
      throw new InvalidDataException($"The GTF texture claims {width}×{height} texels but stores only {texture.Data.Length} bytes.");

    var output = new byte[width * height * 4];
    if (IsDxt(baseFormat))
      _DecodeDxt(texture, output);
    else
      _DecodeTexels(texture, bits / 8, output);

    var remap = texture.Remap;
    if ((remap & 0xFF00) != 0 && remap != GtfTexture.IdentityRemap)
      _ApplyRemap(remap, output);

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = output };
  }

  private static void _DecodeTexels(GtfTexture texture, int size, byte[] output) {
    int width = texture.Width, height = texture.Height;
    TextureSwizzle.StorageIndex order;
    if (texture.IsLinear) {
      var pitch = texture.Pitch == 0 ? width * size : (int)Math.Min(texture.Pitch, int.MaxValue);
      if (pitch < width * size)
        throw new InvalidDataException($"The GTF pitch {pitch} is narrower than a row of {width} texels.");
      order = (x, y) => (int)(((long)y * pitch) / size) + x;
      if (pitch % size != 0)
        throw new InvalidDataException($"The GTF pitch {pitch} is not a whole number of {size}-byte texels.");
    } else {
      var w = TextureSwizzle.NextPowerOfTwo(width);
      var h = TextureSwizzle.NextPowerOfTwo(height);
      order = (x, y) => TextureSwizzle.RsxSwizzledIndex(x, y, w, h);
    }

    var data = texture.Data;
    Span<byte> argb = stackalloc byte[4];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (long)order(x, y) * size;
      if (at < 0 || at + size > data.Length)
        throw new InvalidDataException($"GTF texel ({x}, {y}) lies outside the stored data.");

      _Texel(texture.BaseFormat, data.AsSpan((int)at, size), argb);
      var target = output.AsSpan((y * width + x) * 4, 4);
      target[0] = argb[1];
      target[1] = argb[2];
      target[2] = argb[3];
      target[3] = argb[0];
    }
  }

  /// <summary>Unpacks one big-endian texel into its A, R, G, B inputs.</summary>
  private static void _Texel(byte baseFormat, ReadOnlySpan<byte> source, Span<byte> argb) {
    switch (baseFormat) {
      case FormatB8:
        argb.Fill(source[0]);
        return;
      case FormatA8R8G8B8:
        source.CopyTo(argb);
        return;
      case FormatD8R8G8B8:
        source.CopyTo(argb);
        argb[0] = 255;
        return;
    }

    var v = BinaryPrimitives.ReadUInt16BigEndian(source);
    switch (baseFormat) {
      case FormatA1R5G5B5:
      case FormatD1R5G5B5:
        argb[0] = baseFormat == FormatD1R5G5B5 || v >> 15 != 0 ? (byte)255 : (byte)0;
        argb[1] = _Expand(v >> 10 & 0x1F, 5);
        argb[2] = _Expand(v >> 5 & 0x1F, 5);
        argb[3] = _Expand(v & 0x1F, 5);
        return;
      case FormatA4R4G4B4:
        argb[0] = (byte)((v >> 12 & 0xF) * 17);
        argb[1] = (byte)((v >> 8 & 0xF) * 17);
        argb[2] = (byte)((v >> 4 & 0xF) * 17);
        argb[3] = (byte)((v & 0xF) * 17);
        return;
      case FormatR5G6B5:
        argb[0] = 255;
        argb[1] = _Expand(v >> 11 & 0x1F, 5);
        argb[2] = _Expand(v >> 5 & 0x3F, 6);
        argb[3] = _Expand(v & 0x1F, 5);
        return;
      default: // R5G5B5A1
        argb[0] = (v & 1) != 0 ? (byte)255 : (byte)0;
        argb[1] = _Expand(v >> 11 & 0x1F, 5);
        argb[2] = _Expand(v >> 6 & 0x1F, 5);
        argb[3] = _Expand(v >> 1 & 0x1F, 5);
        return;
    }
  }

  /// <summary>Widens a field by bit replication, the usual unorm expansion.</summary>
  private static byte _Expand(int value, int bits) => (byte)(value << (8 - bits) | value >> (2 * bits - 8));

  /// <summary>DXT blocks are never swizzled and never byte-swapped: block rows in order, padded to the pitch when linear.</summary>
  private static void _DecodeDxt(GtfTexture texture, byte[] output) {
    int width = texture.Width, height = texture.Height;
    var blockSize = texture.BaseFormat == FormatDxt1 ? 8 : 16;
    int blocksX = (width + 3) / 4, blocksY = (height + 3) / 4;
    var rowBytes = blocksX * blockSize;
    var pitch = texture.IsLinear && texture.Pitch != 0 ? (int)Math.Min(texture.Pitch, int.MaxValue) : rowBytes;
    if (pitch < rowBytes)
      throw new InvalidDataException($"The GTF pitch {pitch} is narrower than a row of {blocksX} blocks.");
    if ((long)pitch * (blocksY - 1) + rowBytes > texture.Data.Length)
      throw new InvalidDataException("The GTF DXT texture stores fewer blocks than its size needs.");

    Span<byte> decoded = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      var block = texture.Data.AsSpan(by * pitch + bx * blockSize, blockSize);
      switch (texture.BaseFormat) {
        case FormatDxt1: Bc1Decoder.DecodeBlock(block, decoded); break;
        case FormatDxt23: Bc2Decoder.DecodeBlock(block, decoded); break;
        default: Bc3Decoder.DecodeBlock(block, decoded); break;
      }

      for (var py = 0; py < 4 && by * 4 + py < height; ++py)
        decoded.Slice(py * 16, Math.Min(4, width - bx * 4) * 4).CopyTo(output.AsSpan(((by * 4 + py) * width + bx * 4) * 4));
    }
  }

  /// <summary>
  /// Routes channels as the remap word says: for each output (A, R, G, B) a kind — zero, one or
  /// remapped — in bits 8–15 and the input it reads in bits 0–7 (PSL1GHT <c>GCM_TEXTURE_REMAP_*</c>).
  /// </summary>
  private static void _ApplyRemap(uint remap, byte[] rgba) {
    // Inputs and outputs are numbered A=0, R=1, G=2, B=3; RGBA32 keeps them at 3, 0, 1, 2.
    ReadOnlySpan<int> position = [3, 0, 1, 2];
    Span<byte> input = stackalloc byte[4];
    for (var i = 0; i < rgba.Length; i += 4) {
      for (var c = 0; c < 4; ++c)
        input[c] = rgba[i + position[c]];

      for (var output = 0; output < 4; ++output) {
        var kind = remap >> (8 + 2 * output) & 3;
        var source = (int)(remap >> (2 * output) & 3);
        rgba[i + position[output]] = kind switch {
          0 => 0,
          1 => 255,
          _ => input[source],
        };
      }
    }
  }
}
