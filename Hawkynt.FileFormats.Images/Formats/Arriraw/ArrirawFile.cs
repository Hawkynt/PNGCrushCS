using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Arriraw;

/// <summary>A version-3 ARRIRAW still frame with its metadata and packed Bayer photosites.</summary>
[FormatMagicBytes([0x41, 0x52, 0x52, 0x49, 0x12, 0x34, 0x56, 0x78])]
[FormatMimeType("image/x-arriraw")]
[VerifiedBy(ConformanceOracle.None)]
public sealed class ArrirawFile : IImageFormatReader<ArrirawFile>, IImageToRawImage<ArrirawFile>,
  IImageFromRawImage<ArrirawFile>, IImageFormatWriter<ArrirawFile>, IImageInfoReader<ArrirawFile> {

  private static readonly RawCfaInfo _Cfa = new(RawCfaPattern.Grbg, 12);

  private ArrirawFile(ArrirawFrame frame) => this.Frame = frame;

  /// <summary>Stored frame, with original metadata, optional look curve and packed data.</summary>
  public ArrirawFrame Frame { get; }

  static string IImageFormatMetadata<ArrirawFile>.PrimaryExtension => ".ari";
  static string[] IImageFormatMetadata<ArrirawFile>.FileExtensions => [".ari"];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => ArrirawFrame.ReadAriInfo(header);

  public static ArrirawFile FromSpan(ReadOnlySpan<byte> data) {
    if (!data.StartsWith("ARRI"u8))
      throw new InvalidDataException("Invalid ARI signature; only legacy packed ARRIRAW frames are supported.");
    return new(ArrirawFrame.Parse(data.ToArray()));
  }

  /// <summary>Copy the original serialized frame, including every byte of its metadata and look curve.</summary>
  public static byte[] ToBytes(ArrirawFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Frame.ToBytes();
  }

  /// <summary>Decode the original approximately logarithmic 12-bit codes, not developed RGB.</summary>
  public static RawImage ToRawImage(ArrirawFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var frame = file.Frame;
    return ArrirawPackedEssence.Decode(frame.ImageData.Span, frame.Width, frame.Height, 12, swapPairs: true);
  }

  /// <summary>Pack native GRBG codes losslessly, or create a synthetic mosaic from an RGB picture.</summary>
  public static ArrirawFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var count = (long)image.Width * image.Height;
    if (image.Width <= 0 || image.Height <= 0 || count > Array.MaxLength / 2 || (count & 7) != 0)
      throw new InvalidDataException("ARI requires positive dimensions and a complete number of packed 32-bit words (eight photosites per twelve bytes).");
    if (image.Format != PixelFormat.Cfa16)
      image = _SyntheticMosaic(image, (int)count);

    var payload = ArrirawPackedEssence.Encode(image, 12, swapPairs: true, RawCfaPattern.Grbg);
    var bytes = ArrirawFrame.Compose(image.Width, image.Height, payload, isHde: false);
    return new(ArrirawFrame.Parse(bytes));
  }

  private static RawImage _SyntheticMosaic(RawImage image, int count) {
    if (!image.HasEnoughPixelData || count > Array.MaxLength / 3)
      throw new InvalidDataException("ARI source picture has incomplete or oversized pixel data.");
    var pixels = image.ToRgb24();
    var samples = new byte[count * 2];
    for (var y = 0; y < image.Height; ++y)
    for (var x = 0; x < image.Width; ++x) {
      var i = y * image.Width + x;
      var channel = (y & 1, x & 1) switch {
        (0, 1) => 0,
        (1, 0) => 2,
        _ => 1,
      };
      var value = pixels[i * 3 + channel];
      BinaryPrimitives.WriteUInt16LittleEndian(samples.AsSpan(i * 2), (ushort)((value << 4) | (value >> 4)));
    }
    return new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Cfa16, CfaInfo = _Cfa, PixelData = samples };
  }
}
