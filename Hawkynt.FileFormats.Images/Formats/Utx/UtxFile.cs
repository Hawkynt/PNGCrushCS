using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.EngineTextures;
using FileFormat.Core;

namespace FileFormat.Utx;

/// <summary>How a texture's stored texels are laid out, after the engine generation's format code is resolved.</summary>
public enum UtxPixelFormat {
  P8,
  Dxt1,
  Rgb8,
  Bgra8,
  Dxt3,
  Dxt5,
  L8,

  /// <summary>DXT5 holding a normal map in green and alpha; returned as stored.</summary>
  Dxt5N,

  /// <summary>3Dc, i.e. BC5: two channels.</summary>
  Bc5,
}

/// <summary>
/// An Unreal Engine 1 or 2 texture package (<c>.utx</c>; Unreal, Unreal Tournament, UT2003/2004 and
/// their licensees): a package whose <c>Texture</c> exports carry their mip levels inline.
/// </summary>
/// <remarks>
/// Converted from UE Viewer (MIT): the package summary, name, import and export tables, the UE1/UE2
/// tagged-property encoding, the lazy-array mip layout and the per-generation format codes. Every
/// <c>Texture</c> export is one image of <see cref="IMultiImageFileFormat{TSelf}"/>, in export order,
/// decoded at its largest stored level. Licensee-specific layouts (Splinter Cell, Bioshock, Unreal
/// Championship 2 …) and Unreal Engine 3 packages are not read. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0xC1, 0x83, 0x2A, 0x9E])]
public readonly record struct UtxFile :
  IImageFormatReader<UtxFile>, IImageToRawImage<UtxFile>, IImageFromRawImage<UtxFile>,
  IImageFormatWriter<UtxFile>, IMultiImageFileFormat<UtxFile>, IImageInfoReader<UtxFile> {

  static string IImageFormatMetadata<UtxFile>.PrimaryExtension => ".utx";
  static string[] IImageFormatMetadata<UtxFile>.FileExtensions => [".utx"];
  static UtxFile IImageFormatReader<UtxFile>.FromSpan(ReadOnlySpan<byte> data) => UtxReader.FromSpan(data);
  static byte[] IImageFormatWriter<UtxFile>.ToBytes(UtxFile file) => UtxWriter.ToBytes(file);
  static FormatCapability IImageFormatMetadata<UtxFile>.Capabilities => FormatCapability.MultiImage;

  public const uint Tag = 0x9E2A83C1;

  /// <summary>Killing Floor's package tag; the layout behind it is the UT2004 one (UE Viewer's SPECIAL_TAGS).</summary>
  public const uint KillingFloorTag = 0x9E2A83C2;

  /// <summary>Whether <paramref name="tag"/> starts a UE1/UE2 package this reader understands.</summary>
  public static bool IsPackageTag(uint tag) => tag is Tag or KillingFloorTag;

  /// <summary>Package versions from 100 on are Unreal Engine 2.</summary>
  public const int FirstEngine2Version = 100;

  /// <summary>The UT2004 package version the writer defaults to.</summary>
  public const ushort DefaultVersion = 128;
  public const ushort DefaultLicenseeVersion = 29;

  /// <summary>RF_Public | RF_LoadForClient | RF_LoadForServer | RF_LoadForEdit.</summary>
  public const uint DefaultObjectFlags = 0x00070004;

  /// <summary>The package tag, kept so a Killing Floor package is written back with its own.</summary>
  public uint PackageTag { get; init; } = Tag;

  public ushort FileVersion { get; init; } = DefaultVersion;
  public ushort LicenseeVersion { get; init; } = DefaultLicenseeVersion;
  public uint PackageFlags { get; init; } = 1;
  public byte[] Guid { get; init; } = new byte[16];
  public IReadOnlyList<UtxTexture> Textures { get; init; } = [];

  public bool IsEngine1 => this.FileVersion < FirstEngine2Version;

  public UtxFile() { }

  public static UtxFile FromSpan(ReadOnlySpan<byte> data) => UtxReader.FromSpan(data);

  /// <summary>The package tag followed by a UE1/UE2 file version.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 8)
      return null;

    var version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
    return IsPackageTag(BinaryPrimitives.ReadUInt32LittleEndian(header)) && version is >= UtxReader.MinVersion and <= UtxReader.MaxVersion;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = UtxReader.FromSpan(header);
      if (file.Textures.Count == 0)
        return null;

      var mip = _FirstMip(file.Textures[0]);
      return new(mip?.Width ?? 0, mip?.Height ?? 0, 32, "RGBA", file.Textures[0].Format.ToString(), file.Textures.Count);
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(UtxFile file) => file.Textures.Count;

  public static RawImage ToRawImage(UtxFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(UtxFile file, int index) {
    if (file.Textures.Count == 0)
      throw new InvalidOperationException("The package holds no texture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);

    return Decode(file.Textures[index], file.IsEngine1);
  }

  /// <summary>Wraps any picture as a UT2004 package with one RGBA8 texture of one level: lossless.</summary>
  public static UtxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > UtxReader.MaxDimension || image.Height is <= 0 or > UtxReader.MaxDimension)
      throw new ArgumentException($"An Unreal texture is 1 to {UtxReader.MaxDimension} pixels on a side, not {image.Width}×{image.Height}.", nameof(image));

    return new() {
      Textures = [new UtxTexture { Name = "Image", Format = 5, Mips = [new UtxMip(image.Width, image.Height, image.ToBgra32())] }],
    };
  }

  /// <summary>Resolves a format code: UE1 and UE2 differ from code 6 on.</summary>
  public static UtxPixelFormat ResolveFormat(byte format, bool engine1) => engine1
    ? format switch {
      0 => UtxPixelFormat.P8,
      3 => UtxPixelFormat.Dxt1,
      4 => UtxPixelFormat.Rgb8,
      5 => UtxPixelFormat.Bgra8,
      6 => UtxPixelFormat.Dxt3,
      7 => UtxPixelFormat.Dxt5,
      1 => throw new NotSupportedException("UE1 texture format 1 (RGBA7/RGB32) is not decoded."),
      2 => throw new NotSupportedException("UE1 texture format 2 (RGB16/RGB64) is not decoded."),
      _ => throw new NotSupportedException($"UE1 texture format {format} is unknown."),
    }
    : format switch {
      0 => UtxPixelFormat.P8,
      3 => UtxPixelFormat.Dxt1,
      4 => UtxPixelFormat.Rgb8,
      5 => UtxPixelFormat.Bgra8,
      7 => UtxPixelFormat.Dxt3,
      8 => UtxPixelFormat.Dxt5,
      9 => UtxPixelFormat.L8,
      13 => UtxPixelFormat.Dxt5N,
      14 => UtxPixelFormat.Bc5,
      1 => throw new NotSupportedException("UE2 texture format TEXF_RGBA7 is not decoded."),
      2 => throw new NotSupportedException("UE2 texture format TEXF_RGB16 is not decoded."),
      6 => throw new NotSupportedException("UE2 texture format TEXF_NODATA holds no texels."),
      10 => throw new NotSupportedException("UE2 texture format TEXF_G16 is not decoded."),
      11 => throw new NotSupportedException("UE2 texture format TEXF_RRRGGGBBB is not decoded."),
      12 => throw new NotSupportedException("UE2 texture format TEXF_CxV8U8 is not decoded."),
      _ => throw new NotSupportedException($"UE2 texture format {format} is unknown."),
    };

  internal static byte Log2(int value) {
    byte bits = 0;
    while (bits < 31 && 1 << (bits + 1) <= value)
      ++bits;
    return bits;
  }

  /// <summary>The first level that stores data; some packages leave the largest levels empty.</summary>
  private static UtxMip? _FirstMip(UtxTexture texture) {
    foreach (var mip in texture.Mips)
      if (mip.Data.Length > 0)
        return mip;
    return null;
  }

  /// <summary>
  /// Decodes the first stored level of a UE1 texture's compressed mips (<c>CompMips</c> in
  /// <c>CompFormat</c>), the S3TC copy UT's renderers use instead of the palettised base mips.
  /// </summary>
  public static RawImage DecodeCompressed(UtxFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Textures.Count);
    var texture = file.Textures[index];
    if (!texture.HasComp || texture.CompMips.Count == 0)
      throw new InvalidOperationException($"Texture '{texture.Name}' has no compressed mips.");
    return Decode(texture with { Format = texture.CompFormat, Mips = texture.CompMips, Palette = null }, file.IsEngine1);
  }

  internal static RawImage Decode(UtxTexture texture, bool engine1) {
    var mip = _FirstMip(texture) ?? throw new InvalidDataException($"Texture '{texture.Name}' stores no texels.");
    int width = mip.Width, height = mip.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"Texture '{texture.Name}' has no area ({width}×{height}).");

    var format = ResolveFormat(texture.Format, engine1);
    var block = format switch {
      UtxPixelFormat.Dxt1 => BlockCodec.Bc1,
      UtxPixelFormat.Dxt3 => BlockCodec.Bc2,
      UtxPixelFormat.Dxt5 or UtxPixelFormat.Dxt5N => BlockCodec.Bc3,
      UtxPixelFormat.Bc5 => BlockCodec.Bc5,
      _ => (BlockCodec?)null,
    };
    if (block is { } codec)
      return BlockTexture.Decode(codec, mip.Data, width, height);

    var count = (long)width * height;
    var bytesPerTexel = format switch { UtxPixelFormat.Rgb8 => 3, UtxPixelFormat.Bgra8 => 4, _ => 1 };
    if (count * bytesPerTexel > mip.Data.Length)
      throw new InvalidDataException($"Texture '{texture.Name}' needs {count * bytesPerTexel} bytes but stores {mip.Data.Length}.");

    var data = mip.Data;
    var rgba = new byte[count * 4];
    switch (format) {
      case UtxPixelFormat.P8: {
        var palette = _Palette(texture, engine1);
        for (var i = 0; i < count; ++i)
          palette.AsSpan(data[i] * 4, 4).CopyTo(rgba.AsSpan(i * 4));
        break;
      }
      case UtxPixelFormat.L8:
        for (var i = 0; i < count; ++i) {
          rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = data[i];
          rgba[i * 4 + 3] = 255;
        }

        break;
      default:
        for (var i = 0; i < count; ++i) {
          var s = i * bytesPerTexel;
          rgba[i * 4] = data[s + 2];
          rgba[i * 4 + 1] = data[s + 1];
          rgba[i * 4 + 2] = data[s];
          rgba[i * 4 + 3] = bytesPerTexel == 4 ? data[s + 3] : (byte)255;
        }

        break;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>
  /// The palette as RGBA. UE2 keeps the stored alpha with entry 0 cleared, as UE Viewer does. UE1
  /// renderers ignore palette alpha and only treat entry 0 as transparent on masked textures.
  /// </summary>
  private static byte[] _Palette(UtxTexture texture, bool engine1) {
    if (texture.Palette is not { Length: >= 256 * 4 } stored)
      throw new InvalidDataException($"P8 texture '{texture.Name}' has no 256-entry palette.");

    var palette = stored[..(256 * 4)];
    if (engine1)
      for (var i = 0; i < 256; ++i)
        palette[i * 4 + 3] = 255;

    if (!engine1 || texture.Masked)
      palette[3] = 0;
    return palette;
  }
}
