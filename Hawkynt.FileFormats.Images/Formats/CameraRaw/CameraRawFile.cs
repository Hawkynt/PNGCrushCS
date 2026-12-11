using System;
using FileFormat.Core;

namespace FileFormat.CameraRaw;

/// <summary>In-memory representation of a Camera RAW image (CR2/NEF/ARW/ORF/RW2/PEF/RAF). Stores the embedded preview image as RGB24 pixel data.</summary>
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.IrfanView, ConformanceOracle.FFmpeg)]
public readonly record struct CameraRawFile : IImageFormatReader<CameraRawFile>, IImageToRawImage<CameraRawFile>, IImageFromRawImage<CameraRawFile>, IImageFormatWriter<CameraRawFile>, IImageInfoReader<CameraRawFile> {

  static string IImageFormatMetadata<CameraRawFile>.PrimaryExtension => ".cr2";
  /// <summary>
  /// The names raw files come under. All but the Fujifilm one are TIFF containers, so a file is
  /// readable here whether or not its sensor data is in a compression this understands — the
  /// preview inside it is a picture either way.
  /// </summary>
  static string[] IImageFormatMetadata<CameraRawFile>.FileExtensions => [
    ".cr2", ".nef", ".arw", ".orf", ".ori", ".rw2", ".pef", ".raf", ".raw", ".srw", ".dcs",
    ".dcr", ".kdc", ".srf", ".sr2", ".mos", ".3fr", ".mef", ".nrw", ".rwl", ".erf", ".iiq",
  ];
  /// <summary>
  /// Claims the raw files whose header is unmistakable: Olympus' TIFF variants, whose magic word is
  /// <c>RO</c>, <c>RS</c> or <c>OR</c> where TIFF has 42. Everything else is left to the extension.
  /// </summary>
  static bool? IImageFormatMetadata<CameraRawFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4
       && ((header[0] == 'I' && header[1] == 'I' && header[2] == 'R' && header[3] is (byte)'O' or (byte)'S')
           || (header[0] == 'M' && header[1] == 'M' && header[2] == 'O' && header[3] == 'R'))
      ? true : null;
  static CameraRawFile IImageFormatReader<CameraRawFile>.FromSpan(ReadOnlySpan<byte> data) => CameraRawReader.FromSpan(data);

  /// <summary>
  /// The raws whose sensor encoding is decoded here are known by their own headers (Panasonic's TIFF
  /// magic 0x55, …); the rest are TIFFs like any other and are left to their names.
  /// </summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => CameraRawReader.ClaimsSensor(header) ? true : null;
  static byte[] IImageFormatWriter<CameraRawFile>.ToBytes(CameraRawFile file) => CameraRawWriter.ToBytes(file);

  /// <summary>
  /// The developed picture's size, from the headers alone, for the makers whose sensor encodings are
  /// decoded here; <c>null</c> for the rest, whose picture is whichever preview turns out largest.
  /// </summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => CameraRawReader.ReadSensorInfo(header);

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Raw pixel data in RGB24 interleaved order.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>The identified camera manufacturer.</summary>
  public CameraRawManufacturer Manufacturer { get; init; }

  /// <summary>The camera model string extracted from TIFF tags, if available.</summary>
  public string Model { get; init; }

  /// <summary>
  /// The sensor data the picture was developed from, where the maker's encoding is decoded here
  /// (Fujifilm RAF, Olympus ORF, Panasonic RW2); <c>null</c> where the picture is a stored preview
  /// or came through the generic TIFF path.
  /// </summary>
  public CameraRawSensor? Sensor { get; init; }

  public static RawImage ToRawImage(CameraRawFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static CameraRawFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);

    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
      Manufacturer = CameraRawManufacturer.Generic,
    };
  }
}
