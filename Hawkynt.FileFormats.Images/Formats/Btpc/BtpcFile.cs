using System;
using FileFormat.Core;

namespace FileFormat.Btpc;

/// <summary>A Binary Tree Predictive Coding (BTPC 5) picture by John A. Robinson: grey or RGB, lossless or lossy.</summary>
/// <remarks>
/// An ASCII header "btpc 5.a", a type code, the row and column counts and a NUL-terminated comment,
/// then quantizer spacings and value ranges, then a Huffman-coded binary-tree prediction pyramid.
/// See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x62, 0x74, 0x70, 0x63, 0x20, 0x35, 0x2E])]
public readonly record struct BtpcFile : IImageFormatReader<BtpcFile>, IImageToRawImage<BtpcFile>, IImageFromRawImage<BtpcFile>,
  IImageFormatWriter<BtpcFile>, IImageInfoReader<BtpcFile> {

  static string IImageFormatMetadata<BtpcFile>.PrimaryExtension => ".btpc";
  static string[] IImageFormatMetadata<BtpcFile>.FileExtensions => [".btpc", ".btp"];
  static BtpcFile IImageFormatReader<BtpcFile>.FromSpan(ReadOnlySpan<byte> data) => BtpcReader.FromSpan(data);
  static byte[] IImageFormatWriter<BtpcFile>.ToBytes(BtpcFile file) => BtpcWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>1 for grey, 3 for colour.</summary>
  public int Channels { get; init; }

  /// <summary>Colour coding: 'M' grey, 'G' GRB, 'Y' principal-component colour, 'B'/'C' two-level grey/colour.</summary>
  public char ColourType { get; init; }

  /// <summary>Writer quality: 1-99 quantize (lower is smaller), 100 or 0 is lossless. Not stored in the file.</summary>
  public int Quality { get; init; }

  /// <summary>The header comment, at most 254 characters.</summary>
  public string Comment { get; init; }

  /// <summary>Grey bytes or RGB triplets, rows from the top.</summary>
  public byte[] PixelData { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (channels, _, _, colour, rows, cols, _) = BtpcReader.ParseTypeLine(header);
      return new(cols, rows, channels * 8, channels == 1 ? "Grey" : "RGB", colour is 'Y' ? "BTPC lossy" : "BTPC");
    } catch (Exception) {
      return null;
    }
  }

  public static RawImage ToRawImage(BtpcFile file) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = file.Channels == 1 ? PixelFormat.Gray8 : PixelFormat.Rgb24,
    PixelData = file.PixelData[..],
  };

  public static BtpcFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var converted = image.Format == PixelFormat.Gray8 ? image : image.EnsureFormat(PixelFormat.Rgb24);
    return new() {
      Width = image.Width,
      Height = image.Height,
      Channels = converted.Format == PixelFormat.Gray8 ? 1 : 3,
      Quality = 100,
      Comment = "",
      PixelData = converted.PixelData[..],
    };
  }
}
