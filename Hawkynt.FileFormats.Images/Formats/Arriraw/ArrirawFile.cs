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

  private const int _HEADER_SIZE = 4096;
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
    var bytes = new byte[checked(_HEADER_SIZE + payload.Length)];
    // RDD 30 section 6.1: all-one bits indicate unset metadata.
    bytes.AsSpan(0, _HEADER_SIZE).Fill(0xFF);
    "ARRI\x12\x34\x56\x78"u8.CopyTo(bytes);
    _Put(bytes, 8, _HEADER_SIZE);
    _Put(bytes, 12, 3);
    _Put(bytes, 16, 60);
    _Put(bytes, 20, (uint)image.Width);
    _Put(bytes, 24, (uint)image.Height);
    _Put(bytes, 28, 1);
    _Put(bytes, 32, 1);
    // New mosaics have no camera-defined active crop; both rectangles describe the stored raster.
    foreach (var offset in new[] { 36, 52 }) {
      _Put(bytes, offset, 0);
      _Put(bytes, offset + 4, 0);
      _Put(bytes, offset + 8, (uint)image.Width);
      _Put(bytes, offset + 12, (uint)image.Height);
    }
    _Put(bytes, 68, _HEADER_SIZE);
    _Put(bytes, 72, (uint)payload.Length);
    // No original camera settings, LUT or calibration are known.
    _Put(bytes, 84, 224);
    _Put(bytes, 88, 4);
    _Put(bytes, 236, 0);
    payload.CopyTo(bytes, _HEADER_SIZE);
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

  private static void _Put(Span<byte> data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
}
