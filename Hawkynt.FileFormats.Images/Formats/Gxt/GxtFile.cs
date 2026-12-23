using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gxt;

/// <summary>A PS Vita GXT texture container (<c>SceGxtHeader</c> + <c>SceGxtTextureInfo</c> records).</summary>
/// <remarks>Layout from vitasdk's <c>psp2/gxt.h</c> and <c>gxm.h</c> (MIT), decoding after Scarlet (MIT); see SPEC.md.</remarks>
[FormatMagicBytes([0x47, 0x58, 0x54, 0x00])]
public readonly record struct GxtFile :
  IImageFormatReader<GxtFile>, IImageToRawImage<GxtFile>, IImageFromRawImage<GxtFile>, IImageFormatWriter<GxtFile>,
  IMultiImageFileFormat<GxtFile>, IImageInfoReader<GxtFile> {

  static string IImageFormatMetadata<GxtFile>.PrimaryExtension => ".gxt";
  static string[] IImageFormatMetadata<GxtFile>.FileExtensions => [".gxt"];
  static GxtFile IImageFormatReader<GxtFile>.FromSpan(ReadOnlySpan<byte> data) => GxtReader.FromSpan(data);
  static byte[] IImageFormatWriter<GxtFile>.ToBytes(GxtFile file) => GxtWriter.ToBytes(file);

  /// <summary>Header version 3.01, the one whose texture-info layout the SDK header describes.</summary>
  public const uint Version301 = 0x10000003;

  /// <summary>The header's version word.</summary>
  public uint Version { get; init; }

  /// <summary>Every texture in file order.</summary>
  public IReadOnlyList<GxtTexture> Textures { get; init; }

  /// <summary>The shared 16-entry palettes, 32 bits per entry.</summary>
  public IReadOnlyList<byte[]> P4Palettes { get; init; }

  /// <summary>The shared 256-entry palettes, 32 bits per entry.</summary>
  public IReadOnlyList<byte[]> P8Palettes { get; init; }

  /// <summary>Bytes between the texture-info records and the texture data (a <c>BUV</c> chunk where present), kept as read.</summary>
  public byte[] Extra { get; init; }

  public int Width => this.Textures is { Count: > 0 } t ? t[0].Width : 0;
  public int Height => this.Textures is { Count: > 0 } t ? t[0].Height : 0;

  internal const uint BaseU8 = 0x00000000;
  internal const uint BaseU4U4U4U4 = 0x02000000;
  internal const uint BaseU1U5U5U5 = 0x04000000;
  internal const uint BaseU5U6U5 = 0x05000000;
  internal const uint BaseU8U8 = 0x07000000;
  internal const uint BaseU8U8U8U8 = 0x0C000000;
  internal const uint BaseU2U10U10U10 = 0x0E000000;
  internal const uint BasePvrt2 = 0x80000000;
  internal const uint BasePvrt4 = 0x81000000;
  internal const uint BasePvrtII2 = 0x82000000;
  internal const uint BasePvrtII4 = 0x83000000;
  internal const uint BaseEtc1 = 0x84000000;
  internal const uint BaseUbc1 = 0x85000000;
  internal const uint BaseUbc2 = 0x86000000;
  internal const uint BaseUbc3 = 0x87000000;
  internal const uint BaseUbc4 = 0x88000000;
  internal const uint BaseUbc5 = 0x8A000000;
  internal const uint BaseP4 = 0x94000000;
  internal const uint BaseP8 = 0x95000000;
  internal const uint BaseU8U8U8 = 0x98000000;

  public static GxtFile FromSpan(ReadOnlySpan<byte> data) => GxtReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!GxtReader.TryReadInfo(header, out var version, out var count, out var first))
      return null;

    var bits = BitsPerTexel(first.BaseFormat);
    return new(first.Width, first.Height, bits, first.BaseFormat is BaseP4 or BaseP8 ? "Indexed" : "RGBA",
      $"0x{first.Format:X8} / type 0x{first.Type:X8} / v{version:X8}", count);
  }

  public static int ImageCount(GxtFile file) => file.Textures.Count;

  public static RawImage ToRawImage(GxtFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(GxtFile file, int index) {
    if (file.Textures is not { Count: > 0 })
      throw new InvalidOperationException("The GXT file holds no texture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);

    return Decode(file.Textures[index], file.P4Palettes ?? [], file.P8Palettes ?? []);
  }

  /// <summary>Wraps any picture as one linear U8U8U8U8_ABGR texture (bytes R, G, B, A): lossless.</summary>
  public static GxtFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > ushort.MaxValue || image.Height is <= 0 or > ushort.MaxValue)
      throw new ArgumentException($"A GXT texture is 1 to {ushort.MaxValue} texels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var stride = LinearStride(image.Width);
    var data = new byte[stride * image.Height * 4];
    for (var y = 0; y < image.Height; ++y)
      rgba.AsSpan(y * image.Width * 4, image.Width * 4).CopyTo(data.AsSpan(y * stride * 4));

    return new() {
      Version = Version301,
      Textures = [new GxtTexture { Type = GxtTexture.TypeLinear, Format = BaseU8U8U8U8, Width = image.Width, Height = image.Height, Data = data }],
      P4Palettes = [], P8Palettes = [], Extra = [],
    };
  }

  /// <summary>Texels per stored row of a linear uncompressed texture: the width rounded up to eight (Vita3K's rule).</summary>
  internal static int LinearStride(int width) => (width + 7) & ~7;

  /// <summary>Bits per stored texel, or per texel-equivalent for block formats; 0 for formats not decoded here.</summary>
  internal static int BitsPerTexel(uint baseFormat) => baseFormat switch {
    BaseU8 or BaseP8 => 8,
    BaseP4 or BasePvrt4 or BaseUbc1 or BaseUbc4 or BaseEtc1 => 4,
    BasePvrt2 => 2,
    BaseU4U4U4U4 or BaseU1U5U5U5 or BaseU5U6U5 or BaseU8U8 => 16,
    BaseU8U8U8 => 24,
    BaseU8U8U8U8 or BaseU2U10U10U10 => 32,
    BaseUbc2 or BaseUbc3 or BaseUbc5 => 8,
    _ => 0,
  };

  private static bool _IsBlock(uint baseFormat) => baseFormat is BaseUbc1 or BaseUbc2 or BaseUbc3 or BaseUbc4 or BaseUbc5 or BaseEtc1;

  /// <summary>Decodes the first level (and first face) of one texture to RGBA32.</summary>
  internal static RawImage Decode(GxtTexture texture, IReadOnlyList<byte[]> p4, IReadOnlyList<byte[]> p8) {
    int width = texture.Width, height = texture.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"The GXT texture has no area ({width}×{height}).");

    var baseFormat = texture.BaseFormat;
    var bits = BitsPerTexel(baseFormat);
    if (bits == 0)
      throw new NotSupportedException(baseFormat switch {
        BasePvrtII2 or BasePvrtII4 => "PVRTC-II GXT textures are not decoded: the repository has no PVRTC-II decoder.",
        0x90000000 or 0x91000000 or 0x92000000 => "YUV GXT textures are not decoded.",
        _ => $"GXT base format 0x{baseFormat:X8} is not decoded (signed, float and 16-bit-per-channel formats are refused).",
      });

    var type = texture.Type;
    if (type == GxtTexture.TypeLinearStrided)
      throw new NotSupportedException("Linear-strided GXT textures are not decoded: the stride is not stored in the file.");
    if (type is not (GxtTexture.TypeSwizzled or GxtTexture.TypeCube or GxtTexture.TypeLinear or GxtTexture.TypeTiled
        or GxtTexture.TypeSwizzledArbitrary or GxtTexture.TypeCubeArbitrary))
      throw new NotSupportedException($"GXT texture type 0x{type:X8} is not decoded.");

    // Even the visible area alone must fit in the stored bytes; that bounds every allocation below.
    if ((long)width * height * bits / 8 > texture.Data.Length)
      throw new InvalidDataException($"The GXT texture claims {width}×{height} texels but stores only {texture.Data.Length} bytes.");

    var output = new byte[width * height * 4];
    if (baseFormat is BasePvrt2 or BasePvrt4)
      _DecodePvrtc(texture, output);
    else if (_IsBlock(baseFormat))
      _DecodeBlocks(texture, output);
    else
      _DecodeTexels(texture, _Palette(texture, p4, p8), output);

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = output };
  }

  /// <summary>The storage-index function for elements of a texture <paramref name="width"/> × <paramref name="height"/> elements large.</summary>
  private static TextureSwizzle.StorageIndex _Order(uint type, int width, int height, int linearStride) {
    switch (type) {
      case GxtTexture.TypeLinear:
        return (x, y) => y * linearStride + x;
      case GxtTexture.TypeTiled:
        return (x, y) => TextureSwizzle.VitaTiledIndex(x, y, width);
      default: {
        var w = TextureSwizzle.NextPowerOfTwo(width);
        var h = TextureSwizzle.NextPowerOfTwo(height);
        return (x, y) => TextureSwizzle.VitaSwizzledIndex(x, y, w, h);
      }
    }
  }

  private static void _DecodeTexels(GxtTexture texture, byte[]? palette, byte[] output) {
    int width = texture.Width, height = texture.Height;
    var bits = BitsPerTexel(texture.BaseFormat);
    var order = _Order(texture.Type, width, height, LinearStride(width));
    var data = texture.Data;
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var index = (long)order(x, y);
      var end = (index * bits + bits + 7) / 8;
      if (index < 0 || end > data.Length)
        throw new InvalidDataException($"GXT texel ({x}, {y}) lies outside the stored data.");

      var target = output.AsSpan((y * width + x) * 4, 4);
      if (palette != null) {
        var entry = bits == 4 ? data[index >> 1] >> (int)((index & 1) * 4) & 0xF : data[index];
        palette.AsSpan(entry * 4, 4).CopyTo(target);
      } else
        _DecodeColor(texture.BaseFormat, texture.Swizzle, data.AsSpan((int)(index * bits / 8)), target);
    }
  }

  private static byte[]? _Palette(GxtTexture texture, IReadOnlyList<byte[]> p4, IReadOnlyList<byte[]> p8) {
    if (texture.BaseFormat is not (BaseP4 or BaseP8))
      return null;

    var list = texture.BaseFormat == BaseP4 ? p4 : p8;
    if (texture.PaletteIndex < 0 || texture.PaletteIndex >= list.Count)
      throw new InvalidDataException($"The GXT texture uses palette {texture.PaletteIndex} of {list.Count}.");

    var stored = list[texture.PaletteIndex];
    var palette = new byte[stored.Length];
    for (var i = 0; i + 4 <= stored.Length; i += 4)
      _DecodeColor(BaseU8U8U8U8, texture.Swizzle, stored.AsSpan(i), palette.AsSpan(i, 4));
    return palette;
  }

  private static void _DecodeBlocks(GxtTexture texture, byte[] output) {
    int width = texture.Width, height = texture.Height;
    var baseFormat = texture.BaseFormat;
    var blockSize = baseFormat is BaseUbc1 or BaseUbc4 or BaseEtc1 ? 8 : 16;
    int blocksX = (width + 3) / 4, blocksY = (height + 3) / 4;
    if (texture.Type == GxtTexture.TypeTiled)
      throw new NotSupportedException("Tiled block-compressed GXT textures are not decoded: no source describes their tile layout.");

    var order = _Order(texture.Type, blocksX, blocksY, blocksX);
    var data = texture.Data;
    Span<byte> decoded = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      var at = (long)order(bx, by) * blockSize;
      if (at < 0 || at + blockSize > data.Length)
        throw new InvalidDataException($"GXT block ({bx}, {by}) lies outside the stored data.");

      var block = data.AsSpan((int)at, blockSize);
      switch (baseFormat) {
        case BaseUbc1: Bc1Decoder.DecodeBlock(block, decoded); break;
        case BaseUbc2: Bc2Decoder.DecodeBlock(block, decoded); break;
        case BaseUbc3: Bc3Decoder.DecodeBlock(block, decoded); break;
        case BaseUbc4: Bc4Decoder.DecodeBlock(block, decoded); break;
        case BaseUbc5: Bc5Decoder.DecodeBlock(block, decoded); break;
        default: Etc1Decoder.DecodeBlock(block, decoded); break;
      }

      for (var py = 0; py < 4 && by * 4 + py < height; ++py)
      for (var px = 0; px < 4 && bx * 4 + px < width; ++px) {
        var source = decoded.Slice((py * 4 + px) * 4, 4);
        var target = output.AsSpan(((by * 4 + py) * width + bx * 4 + px) * 4, 4);
        switch (baseFormat) {
          case BaseUbc4:
            _Swizzle1(source[0], texture.Swizzle, target);
            break;
          case BaseUbc5:
            _Swizzle2(source[0], source[1], texture.Swizzle, target);
            break;
          default:
            source.CopyTo(target);
            // 1BGR forces alpha to one; ETC1 has no other form.
            if (baseFormat == BaseEtc1 || texture.Swizzle == 4)
              target[3] = 255;
            break;
        }
      }
    }
  }

  private static void _DecodePvrtc(GxtTexture texture, byte[] output) {
    // PVRTC data carries its own Morton order, so no texture-type reordering applies; the decoder
    // works on the power-of-two rectangle the data was compressed at (at least 8×8, or 16×8 at 2 bpp).
    var bits = texture.BaseFormat == BasePvrt2 ? 2 : 4;
    var w = Math.Max(TextureSwizzle.NextPowerOfTwo(texture.Width), bits == 2 ? 16 : 8);
    var h = Math.Max(TextureSwizzle.NextPowerOfTwo(texture.Height), 8);
    var needed = (long)w * h * bits / 8;
    if (needed > texture.Data.Length)
      throw new InvalidDataException($"The PVRTC GXT texture needs {needed} bytes for its {w}×{h} rectangle but stores {texture.Data.Length}.");

    var square = new byte[w * h * 4];
    if (bits == 2)
      PvrtcDecoder.Decode2Bpp(texture.Data, w, h, square);
    else
      PvrtcDecoder.Decode4Bpp(texture.Data, w, h, square);

    for (var y = 0; y < texture.Height; ++y)
      square.AsSpan(y * w * 4, texture.Width * 4).CopyTo(output.AsSpan(y * texture.Width * 4));
    if (texture.Swizzle == 4)
      for (var i = 3; i < output.Length; i += 4)
        output[i] = 255;
  }

  /// <summary>The channel order of a four-component format, most significant field first; 'X' is a field read as opaque alpha.</summary>
  private static readonly string[] _Swizzle4 = ["ABGR", "ARGB", "RGBA", "BGRA", "XBGR", "XRGB", "RGBX", "BGRX"];

  /// <summary>Expands one stored texel of a plain base format to RGBA.</summary>
  private static void _DecodeColor(uint baseFormat, int swizzle, ReadOnlySpan<byte> source, Span<byte> rgba) {
    switch (baseFormat) {
      case BaseU8:
        _Swizzle1(source[0], swizzle, rgba);
        return;
      case BaseU8U8:
        _Swizzle2(source[0], source[1], swizzle, rgba);
        return;
      case BaseU5U6U5:
        _Unpack(BinaryPrimitives.ReadUInt16LittleEndian(source), swizzle == 1 ? "RGB" : "BGR", 0, [5, 6, 5], rgba);
        return;
      case BaseU8U8U8:
        _Unpack((uint)(source[0] | source[1] << 8 | source[2] << 16), swizzle == 1 ? "RGB" : "BGR", 0, [8, 8, 8], rgba);
        return;
      case BaseU4U4U4U4:
        _Unpack(BinaryPrimitives.ReadUInt16LittleEndian(source), _Swizzle4[swizzle], 4, [4, 4, 4], rgba);
        return;
      case BaseU1U5U5U5:
        _Unpack(BinaryPrimitives.ReadUInt16LittleEndian(source), _Swizzle4[swizzle], 1, [5, 5, 5], rgba);
        return;
      case BaseU8U8U8U8:
        _Unpack(BinaryPrimitives.ReadUInt32LittleEndian(source), _Swizzle4[swizzle], 8, [8, 8, 8], rgba);
        return;
      case BaseU2U10U10U10:
        _Unpack(BinaryPrimitives.ReadUInt32LittleEndian(source), _Swizzle4[swizzle], 2, [10, 10, 10], rgba);
        return;
      default:
        throw new NotSupportedException($"GXT base format 0x{baseFormat:X8} is not a plain colour format.");
    }
  }

  /// <summary>
  /// Splits a packed texel into fields from the most significant end in <paramref name="order"/>,
  /// the alpha (or X) field <paramref name="alphaBits"/> wide and the colour fields as given.
  /// </summary>
  private static void _Unpack(uint value, string order, int alphaBits, ReadOnlySpan<int> colorBits, Span<byte> rgba) {
    var shift = alphaBits;
    foreach (var width in colorBits)
      shift += width;

    rgba[3] = 255;
    var color = 0;
    foreach (var channel in order) {
      var bits = channel is 'A' or 'X' ? alphaBits : colorBits[color++];
      shift -= bits;
      var field = value >> shift & ((1u << bits) - 1);
      var max = (1u << bits) - 1;
      var expanded = (byte)((field * 255 + max / 2) / max);
      switch (channel) {
        case 'R': rgba[0] = expanded; break;
        case 'G': rgba[1] = expanded; break;
        case 'B': rgba[2] = expanded; break;
        case 'A': rgba[3] = expanded; break;
      }
    }
  }

  /// <summary>One-component swizzles: the letters name the A, B, G, R outputs.</summary>
  private static void _Swizzle1(byte r, int swizzle, Span<byte> rgba) {
    (rgba[0], rgba[1], rgba[2], rgba[3]) = swizzle switch {
      1 => (r, (byte)0, (byte)0, (byte)0),        // 000R
      2 => (r, (byte)255, (byte)255, (byte)255),  // 111R
      3 => (r, r, r, r),                          // RRRR
      4 => (r, r, r, (byte)0),                    // 0RRR
      5 => (r, r, r, (byte)255),                  // 1RRR
      6 => ((byte)0, (byte)0, (byte)0, r),        // R000
      7 => ((byte)255, (byte)255, (byte)255, r),  // R111
      _ => (r, (byte)0, (byte)0, (byte)255),      // R
    };
  }

  /// <summary>Two-component swizzles: R is the low byte, G the high one; the letters name the A, B, G, R outputs.</summary>
  private static void _Swizzle2(byte r, byte g, int swizzle, Span<byte> rgba) {
    (rgba[0], rgba[1], rgba[2], rgba[3]) = swizzle switch {
      1 => (r, g, (byte)0, (byte)0),   // 00GR
      2 => (r, r, r, g),               // GRRR
      3 => (g, g, g, r),               // RGGG
      4 => (r, g, r, g),               // GRGR
      5 => (g, r, (byte)0, (byte)0),   // 00RG
      _ => (r, g, (byte)0, (byte)255), // GR
    };
  }
}
