using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.EaSsh;

/// <summary>An EA PlayStation 2 shape archive (<c>.ssh</c>, signature <c>SHPS</c>): the PS2 variant of the FSH container.</summary>
/// <remarks>
/// The FSH layout — signature, size, entry count, version tag and an 8-byte directory — with PS2
/// image types: 4- and 8-bit palettized, RGBA5551, RGB888 and RGBA8888, alpha on the GS scale where
/// 0x80 is opaque. Indices may be stored in GS swizzled order, palettes in CSM1 order, and image
/// data or the whole file RefPack compressed. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x53, 0x48, 0x50, 0x53])]
public readonly record struct EaSshFile
  : IImageFormatReader<EaSshFile>, IImageToRawImage<EaSshFile>, IImageFromRawImage<EaSshFile>,
    IImageFormatWriter<EaSshFile>, IMultiImageFileFormat<EaSshFile>, IImageInfoReader<EaSshFile> {

  static string IImageFormatMetadata<EaSshFile>.PrimaryExtension => ".ssh";
  static string[] IImageFormatMetadata<EaSshFile>.FileExtensions => [".ssh"];
  static FormatCapability IImageFormatMetadata<EaSshFile>.Capabilities => FormatCapability.MultiImage;
  static EaSshFile IImageFormatReader<EaSshFile>.FromSpan(ReadOnlySpan<byte> data) => EaSshReader.FromSpan(data);
  static byte[] IImageFormatWriter<EaSshFile>.ToBytes(EaSshFile file) => EaSshWriter.ToBytes(file);

  /// <summary>The four-character version tag, such as <c>G354</c>.</summary>
  public string Version { get; init; }

  /// <summary>The images, in directory order.</summary>
  public IReadOnlyList<EaSshEntry> Entries { get; init; }

  public static int ImageCount(EaSshFile file) => file.Entries.Count;

  public static RawImage ToRawImage(EaSshFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(EaSshFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Entries.Count);
    return EaSshDecoder.Decode(file.Entries[index], file.Entries);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < 16 + 8 || !header.StartsWith("SHPS"u8))
      return null;

    var count = BitConverter.ToInt32(header[8..12]);
    var offset = BitConverter.ToInt32(header[20..24]);
    if (count < 1 || offset < 0 || offset + 16 > header.Length)
      return null;

    var type = header[offset] & 0x7F;
    return new(BitConverter.ToUInt16(header[(offset + 4)..]), BitConverter.ToUInt16(header[(offset + 6)..]),
      type switch { 1 => 4, 2 => 8, 3 => 16, 4 => 24, _ => 32 }, $"0x{type:X2}", (header[offset] & 0x80) != 0 ? "RefPack" : "None", count);
  }

  /// <summary>A one-image archive holding the picture as RGBA8888, unswizzled, alpha on the GS scale.</summary>
  public static EaSshFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(image), "SSH dimensions must fit in unsigned 16-bit words.");

    var rgba = image.ToRgba32()[..(image.Width * image.Height * 4)];
    for (var i = 3; i < rgba.Length; i += 4)
      rgba[i] = EaSshDecoder.ToGsAlpha(rgba[i]);

    return new() {
      Version = "G354",
      Entries = [new EaSshEntry { Tag = "img0", Type = EaSshDecoder.Rgba8888, Width = image.Width, Height = image.Height, Data = rgba }],
    };
  }
}
