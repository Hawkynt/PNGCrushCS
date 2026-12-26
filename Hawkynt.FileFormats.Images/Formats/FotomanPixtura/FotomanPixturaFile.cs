using System;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.FotomanPixtura;

/// <summary>A Logitech Fotoman Pixtura raw capture (<c>.pxn</c>): a 768x512 Kodak RADC mosaic behind a short header.</summary>
/// <remarks>
/// The file starts with the NUL-terminated string <c>PXN</c>, which is how LibRaw recognises it; the
/// sensor data starts at byte 3632 and is Kodak's RADC coding, the same one the QuickTake 150 uses,
/// decoded by the shared <see cref="KodakRadcDecoder"/>. Read-only: RADC is a lossy coding with no
/// encoder anywhere to hold one to. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x50, 0x58, 0x4E, 0x00])]
[FormatMimeType("image/x-logitech-pxn")]
public readonly record struct FotomanPixturaFile :
  IImageFormatReader<FotomanPixturaFile>, IImageToRawImage<FotomanPixturaFile>, IImageInfoReader<FotomanPixturaFile> {

  /// <summary>Where the RADC data starts (LibRaw's <c>data_offset</c>).</summary>
  public const int DataOffset = 3632;

  public const int SensorWidth = 768;

  public const int SensorHeight = 512;

  private const string _CODEC = "Kodak RADC";

  static string IImageFormatMetadata<FotomanPixturaFile>.PrimaryExtension => ".pxn";
  static string[] IImageFormatMetadata<FotomanPixturaFile>.FileExtensions => [".pxn"];
  static FotomanPixturaFile IImageFormatReader<FotomanPixturaFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);

  /// <summary>The decoded 768x512 GRBG mosaic, linearised by RADC's curve to 14 bits.</summary>
  public CameraRawSensor Sensor { get; init; }

  /// <summary>The header bytes before the sensor data, kept verbatim; only the leading <c>PXN</c> is understood.</summary>
  public byte[] Header { get; init; }

  public int Width => SensorWidth;

  public int Height => SensorHeight;

  private static bool _Claims(ReadOnlySpan<byte> data) => data.Length >= 4 && data.StartsWith("PXN\0"u8);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Claims(header) ? new(SensorWidth, SensorHeight, 24, "RGB (Bayer)", _CODEC) : null;

  public static FotomanPixturaFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_Claims(data))
      throw new InvalidDataException("Not a Fotoman Pixtura file: the NUL-terminated 'PXN' signature is missing.");
    if (data.Length <= DataOffset)
      throw new InvalidDataException($"Fotoman Pixtura file ends before its sensor data at byte {DataOffset}.");

    var samples = KodakRadcDecoder.Decode(data[DataOffset..], SensorWidth, SensorHeight);
    return new() {
      Header = data[..DataOffset].ToArray(),
      Sensor = new() {
        Width = SensorWidth,
        Height = SensorHeight,
        Samples = samples,
        BitsPerSample = 14,
        WhiteLevel = 0x3FFF,
        CfaWidth = 2,
        CfaHeight = 2,
        CfaPattern = [1, 0, 2, 1],
        Codec = _CODEC,
      },
    };
  }

  /// <summary>Develops the mosaic with the shared raw renderer.</summary>
  public static RawImage ToRawImage(FotomanPixturaFile file) {
    var (width, height, rgb) = SensorRenderer.Render(file.Sensor);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
