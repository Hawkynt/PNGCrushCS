using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CameraRaw;

/// <summary>A read-only Phase One IIQ/CAP sensor image or Enhanced Image Package (EIP).</summary>
/// <remarks>
/// Sensor samples come from the Phase One private Raw directory, not the TIFF preview. RawFormat
/// 0, 1, 2, 3 (IIQ L), 5 (IIQ S), 6 (IIQ Sv2) and 8 (IIQ L16) are decoded. EIP wraps a unique
/// IIQ or CAP member in ZIP. Encoding the camera's proprietary sensor data is out of scope.
/// </remarks>
[FormatDetectionPriority(40)]
public sealed class PhaseOneFile : IImageFormatReader<PhaseOneFile>, IImageToRawImage<PhaseOneFile>, IImageInfoReader<PhaseOneFile> {
  static string IImageFormatMetadata<PhaseOneFile>.PrimaryExtension => ".iiq";
  static string[] IImageFormatMetadata<PhaseOneFile>.FileExtensions => [".iiq", ".cap", ".eip"];
  static PhaseOneFile IImageFormatReader<PhaseOneFile>.FromSpan(ReadOnlySpan<byte> data) => new() { Image = PhaseOneSensorDecoder.ReadImage(data.ToArray()) };

  /// <summary>Returns true only for the private Raw header or a complete EIP containing it.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => PhaseOneSensorDecoder.Claims(header) || PhaseOneSensorDecoder.ClaimsPackage(header);

  /// <summary>Reads the developed image size without decompressing the sensor rows.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var sensor = PhaseOneSensorDecoder.ReadHeader(header.ToArray());
      var (width, height) = SensorRenderer.OutputSize(sensor);
      return new(width, height, 24, "RGB", sensor.Codec);
    } catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException) {
      return null;
    }
  }

  /// <summary>The decoded CFA and its developed picture.</summary>
  public required CameraRawFile Image { get; init; }

  public static RawImage ToRawImage(PhaseOneFile file) => CameraRawFile.ToRawImage(file.Image);
}
