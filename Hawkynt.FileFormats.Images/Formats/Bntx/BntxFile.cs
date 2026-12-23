using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;

namespace FileFormat.Bntx;

/// <summary>A Nintendo Switch texture archive (BNTX): one or more <c>nn::gfx</c> textures in Tegra X1 block-linear layout.</summary>
/// <remarks>
/// Every array layer of every texture is one picture, decoded at its first level. Pointers are
/// 64-bit file offsets, relocated at run time. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x42, 0x4E, 0x54, 0x58, 0x00, 0x00, 0x00, 0x00])]
[FormatMimeType("image/x-nintendo-bntx")]
public sealed record BntxFile
  : IImageFormatReader<BntxFile>, IImageToRawImage<BntxFile>, IImageFromRawImage<BntxFile>, IImageFormatWriter<BntxFile>, IImageInfoReader<BntxFile>, IMultiImageFileFormat<BntxFile> {

  /// <summary>The largest side the Tegra X1 texture unit addresses.</summary>
  public const int MaxDimension = 16384;

  static string IImageFormatMetadata<BntxFile>.PrimaryExtension => ".bntx";
  static string[] IImageFormatMetadata<BntxFile>.FileExtensions => [".bntx"];
  static FormatCapability IImageFormatMetadata<BntxFile>.Capabilities => FormatCapability.MultiImage;
  static BntxFile IImageFormatReader<BntxFile>.FromSpan(ReadOnlySpan<byte> data) => BntxReader.FromSpan(data);
  static BntxFile IImageFormatReader<BntxFile>.FromFile(FileInfo file) => BntxReader.FromFile(file);
  static byte[] IImageFormatWriter<BntxFile>.ToBytes(BntxFile file) => BntxWriter.ToBytes(file);

  /// <summary>The internal file name.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>The platform: <c>NX  </c> for the Switch, <c>Ounc</c> for the Switch 2.</summary>
  public string Platform { get; init; } = "NX  ";

  public byte VersionMicro { get; init; }
  public byte VersionMinor { get; init; }
  public ushort VersionMajor { get; init; } = 4;

  /// <summary>The base-2 logarithm of the file alignment.</summary>
  public byte AlignmentShift { get; init; } = 12;

  /// <summary>The textures in pointer-table order.</summary>
  public IReadOnlyList<BntxTexture> Textures { get; init; } = [];

  /// <summary>Whether GOBs use the Switch 2 order.</summary>
  public bool IsSwitch2 => this.Platform.Equals("Ounc", StringComparison.OrdinalIgnoreCase);

  public static int ImageCount(BntxFile file) {
    var count = 0;
    foreach (var texture in file.Textures)
      count += Math.Max(1, texture.ArrayLength);

    return count;
  }

  /// <summary>Reads the size and format of the first texture when the header holds it.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (count, format, width, height) = BntxReader.ReadFirstTexture(header);
      var bits = BntxPixelFormat.TryDescribe(format, out var bw, out var bh, out var bytes, out _) ? bytes * 8 / (bw * bh) : 0;
      return new(width, height, bits, $"nn::gfx 0x{format:X4}", null, count);
    } catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException) {
      return null;
    }
  }

  /// <summary>Decodes the first layer of the first texture.</summary>
  public static RawImage ToRawImage(BntxFile file) => ToRawImage(file, 0);

  /// <summary>Decodes picture <paramref name="index"/>, counting every array layer of every texture, at its first level.</summary>
  public static RawImage ToRawImage(BntxFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    foreach (var texture in file.Textures) {
      var layers = Math.Max(1, texture.ArrayLength);
      if (index < layers)
        return DecodeLevel(texture, index, 0, file.IsSwitch2);

      index -= layers;
    }

    throw new ArgumentOutOfRangeException(nameof(index), "The file has fewer pictures.");
  }

  /// <summary>Decodes one level of one array layer of a texture to RGBA.</summary>
  public static RawImage DecodeLevel(BntxTexture texture, int layer, int level, bool switch2 = false) {
    ArgumentNullException.ThrowIfNull(texture);
    var width = Math.Max(1, texture.Width >> level);
    var height = Math.Max(1, texture.Height >> level);
    var linear = BntxLayout.Untile(texture, layer, level, switch2);
    var rgba = new byte[checked(width * height * 4)];
    BntxPixelFormat.Decode(texture.Format, linear, width, height, texture.ChannelMapping, rgba);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Builds a one-texture file holding the picture losslessly as R8G8B8A8_UNORM in block-linear layout, without smaller levels.</summary>
  public static BntxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > MaxDimension || image.Height is <= 0 or > MaxDimension)
      throw new ArgumentException($"A BNTX texture of {image.Width}x{image.Height} cannot be stored; sides run from 1 to {MaxDimension}.", nameof(image));

    var blockHeight = TextureSwizzle.TegraBlockHeight(image.Height);
    var texture = new BntxTexture {
      Name = "texture",
      Format = BntxPixelFormat.R8G8B8A8Unorm,
      Width = image.Width,
      Height = image.Height,
      PackagedLayout = (ulong)TextureSwizzle.Log2(blockHeight),
    };
    return new() { Name = "texture", Textures = [texture with { Data = BntxLayout.Tile(texture, image.ToRgba32()) }] };
  }
}
