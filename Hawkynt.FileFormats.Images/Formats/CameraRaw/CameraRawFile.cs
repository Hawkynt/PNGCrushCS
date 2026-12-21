using System;
using FileFormat.Core;

namespace FileFormat.CameraRaw;

/// <summary>In-memory representation of a Camera RAW image (CR2/NEF/ARW/ORF/RW2/PEF/RAF). Stores the embedded preview image as RGB24 pixel data.</summary>
[FormatMagicBytes([0x46, 0x55, 0x4A, 0x49, 0x46, 0x49, 0x4C, 0x4D, 0x43, 0x43, 0x44, 0x2D, 0x52, 0x41, 0x57])] // FUJIFILMCCD-RAW
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.IrfanView, ConformanceOracle.FFmpeg)]
public readonly record struct CameraRawFile : IImageFormatReader<CameraRawFile>, IImageToRawImage<CameraRawFile>, IImageFromRawImage<CameraRawFile>, IImageFormatWriter<CameraRawFile>, IImageInfoReader<CameraRawFile>, IMultiImageFileFormat<CameraRawFile> {

  static string IImageFormatMetadata<CameraRawFile>.PrimaryExtension => ".cr2";
  /// <summary>
  /// The names raw files come under. All but the Fujifilm one are TIFF containers, so a file is
  /// readable here whether or not its sensor data is in a compression this understands — the
  /// preview inside it is a picture either way.
  /// </summary>
  static string[] IImageFormatMetadata<CameraRawFile>.FileExtensions => [
    ".cr2", ".nef", ".arw", ".orf", ".ori", ".rw2", ".pef", ".ptx", ".raf", ".raw", ".srw", ".dcs",
    ".dcr", ".kdc", ".fff", ".srf", ".sr2", ".mos", ".3fr", ".mef", ".nrw", ".rwl", ".erf", ".iiq",
  ];
  static CameraRawFile IImageFormatReader<CameraRawFile>.FromSpan(ReadOnlySpan<byte> data) => CameraRawReader.FromSpan(data);

  /// <summary>
  /// The raws whose sensor encoding is decoded here are known by their own headers (Panasonic's TIFF
  /// magic 0x55, Olympus' IIRO/IIRS/MMOR, …); the rest are TIFFs like any other and are left to their names.
  /// </summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => CameraRawReader.ClaimsSensor(header) ? true : null;
  static FormatCapability IImageFormatMetadata<CameraRawFile>.Capabilities => FormatCapability.MultiImage;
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
  /// (Fujifilm RAF, Olympus ORF, Panasonic RW2, Pentax PEF); <c>null</c> where the picture is a stored preview
  /// or came through the generic TIFF path.
  /// </summary>
  public CameraRawSensor? Sensor { get; init; }

  /// <summary>Further pixel-shift exposures, not the embedded previews of the first frame.</summary>
  internal CameraRawSensor[]? AdditionalSensors { get; init; }

  public static int ImageCount(CameraRawFile file) => 1 + (file.AdditionalSensors?.Length ?? 0);

  public static RawImage ToRawImage(CameraRawFile file, int index) {
    if ((uint)index >= (uint)ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index));
    if (index == 0)
      return ToRawImage(file);

    var (width, height, rgb) = SensorRenderer.Render(file.AdditionalSensors![index - 1]);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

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
