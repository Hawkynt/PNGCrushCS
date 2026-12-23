using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.VFlashPtx;

/// <summary>A VTech V.Flash PTX picture: a 44-byte little-endian header and 16-bit texels.</summary>
/// <remarks>
/// Each texel holds red in bits 0–4, green in 5–9 and blue in 10–14; a set bit 15 marks the texel
/// transparent. The texels start at the offset the first word gives, 44 in every known file. The
/// file has no magic, so it is recognised by the fixed parts of its header: an offset of at least
/// 44, sixteen bits a texel, eighteen bytes of nought and the second copy of the size. <c>.ptx</c> is also Pentax raw (a TIFF) and stays with that format. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(900)]
public readonly record struct VFlashPtxFile
  : IImageFormatReader<VFlashPtxFile>, IImageToRawImage<VFlashPtxFile>, IImageFromRawImage<VFlashPtxFile>,
    IImageFormatWriter<VFlashPtxFile>, IImageInfoReader<VFlashPtxFile> {

  /// <summary>Bytes in the header, and the data offset every known file states.</summary>
  public const int HeaderSize = 0x2C;

  /// <summary>The value every known file has at offset 6.</summary>
  public const ushort DefaultField06 = 0x01E0;

  /// <summary>The value every known file has at offset 0x26.</summary>
  public const ushort DefaultField26 = 0x0400;

  /// <summary>The bit that marks a texel transparent.</summary>
  public const ushort TransparentBit = 0x8000;

  static string IImageFormatMetadata<VFlashPtxFile>.PrimaryExtension => ".ptx";
  static string[] IImageFormatMetadata<VFlashPtxFile>.FileExtensions => [".ptx"];
  static VFlashPtxFile IImageFormatReader<VFlashPtxFile>.FromSpan(ReadOnlySpan<byte> data) => VFlashPtxReader.FromSpan(data);
  static byte[] IImageFormatWriter<VFlashPtxFile>.ToBytes(VFlashPtxFile file) => VFlashPtxWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<VFlashPtxFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))])
  ];

  /// <summary>A header whose fixed fields all agree is taken; anything else is left to other formats.</summary>
  static bool? IImageFormatMetadata<VFlashPtxFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => VFlashPtxReader.IsFullHeader(header) ? true : null;

  /// <summary>Among the <c>.ptx</c> formats, accepts a file whose header is readable and whose texels fit in it.</summary>
  static bool? IImageFormatMetadata<VFlashPtxFile>.MatchesContent(ReadOnlySpan<byte> data)
    => VFlashPtxReader.IsHeader(data) && VFlashPtxReader.FitsTexels(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => VFlashPtxReader.IsFullHeader(header) || VFlashPtxReader.IsHeader(header)
      ? new(VFlashPtxReader.ReadUInt16(header, 8), VFlashPtxReader.ReadUInt16(header, 10), 16, "BGR555 with 1-bit transparency")
      : null;

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The unexplained word at offset 6, 0x01E0 in every known file.</summary>
  public ushort Field06 { get; init; }

  /// <summary>The unexplained word at offset 0x24, nought in every known file.</summary>
  public ushort Field24 { get; init; }

  /// <summary>The unexplained word at offset 0x26, 0x0400 in every known file.</summary>
  public ushort Field26 { get; init; }

  /// <summary>The unexplained double word at offset 0x28; it differs between files and looks like an address.</summary>
  public uint Field28 { get; init; }

  /// <summary>Whatever the file holds between the 44-byte header and the offset its first word gives; usually nothing.</summary>
  public byte[] HeaderPadding { get; init; }

  /// <summary>The texels as stored, rows from the top.</summary>
  public ushort[] Texels { get; init; }

  /// <summary>Expands the texels to RGBA, with alpha nought where bit 15 is set.</summary>
  public static RawImage ToRawImage(VFlashPtxFile file) {
    var texels = file.Texels ?? throw new InvalidDataException("The PTX picture has no texels.");
    if (texels.Length != (long)file.Width * file.Height)
      throw new InvalidDataException($"A {file.Width}x{file.Height} PTX picture needs {(long)file.Width * file.Height} texels; {texels.Length} are present.");

    var rgba = new byte[texels.Length * 4];
    for (var i = 0; i < texels.Length; ++i) {
      var value = texels[i];
      rgba[i * 4] = _Expand(value & 0x1F);
      rgba[i * 4 + 1] = _Expand(value >> 5 & 0x1F);
      rgba[i * 4 + 2] = _Expand(value >> 10 & 0x1F);
      rgba[i * 4 + 3] = (value & TransparentBit) != 0 ? (byte)0 : (byte)0xFF;
    }

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Reduces a picture to five bits a channel; a texel whose alpha is below half becomes transparent.</summary>
  public static VFlashPtxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > ushort.MaxValue || image.Height is <= 0 or > ushort.MaxValue)
      throw new ArgumentException($"A PTX picture of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var rgba = image.ToRgba32();
    var texels = new ushort[image.Width * image.Height];
    for (var i = 0; i < texels.Length; ++i) {
      var value = rgba[i * 4] >> 3 | (rgba[i * 4 + 1] >> 3) << 5 | (rgba[i * 4 + 2] >> 3) << 10;
      if (rgba[i * 4 + 3] < 0x80)
        value |= TransparentBit;

      texels[i] = (ushort)value;
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Field06 = DefaultField06,
      Field26 = DefaultField26,
      HeaderPadding = [],
      Texels = texels,
    };
  }

  private static byte _Expand(int five) => (byte)(five << 3 | five >> 2);
}
