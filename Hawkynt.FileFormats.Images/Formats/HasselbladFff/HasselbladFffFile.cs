using System;
using System.IO;
using System.Linq;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.HasselbladFff;

/// <summary>Hasselblad / Imacon Flexible File Format sensor captures (.fff), not the MAGGI portrait record.</summary>
/// <remarks>
/// Reads the TIFF raw directories, unpacked 16-bit strips, Hasselblad's pair-packed lossless JPEG,
/// and the Ixpress private CFA/RGB payload. Independently stored captures are exposed as pages.
/// The exact sensor samples are available through <see cref="ReadSensor"/>; conversion develops
/// the selected page to RGB24 using the common camera raw renderer. No writer is provided: a
/// developed image does not contain the original photosites or proprietary capture metadata.
/// See the adjacent SPEC.md and attribution notice for provenance and limitations.
/// </remarks>
[FormatMimeType("image/x-hasselblad-fff")]
[FormatDetectionPriority(20)]
public sealed class HasselbladFffFile : IImageFormatReader<HasselbladFffFile>, IImageToRawImage<HasselbladFffFile>,
  IImageInfoReader<HasselbladFffFile>, IMultiImageFileFormat<HasselbladFffFile> {

  static string IImageFormatMetadata<HasselbladFffFile>.PrimaryExtension => ".fff";
  static string[] IImageFormatMetadata<HasselbladFffFile>.FileExtensions => [".fff"];
  static FormatCapability IImageFormatMetadata<HasselbladFffFile>.Capabilities => FormatCapability.MultiImage;

  private readonly byte[] _data;
  private readonly HasselbladFffReader.Capture[] _captures;
  private readonly CameraRawSensor _first;

  private HasselbladFffFile(byte[] data, HasselbladFffReader.Capture[] captures) {
    this._data = data;
    this._captures = captures;
    this._first = HasselbladFffReader.Decode(data, captures[0], 0);
  }

  /// <summary>Tests the TIFF raw signature instead of relying on the shared .fff extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => HasselbladFffReader.Claims(header);

  /// <summary>Reads the FFF directories and validates the first sensor capture.</summary>
  public static HasselbladFffFile FromSpan(ReadOnlySpan<byte> data) {
    var bytes = data.ToArray();
    return new(bytes, HasselbladFffReader.ReadCaptures(bytes));
  }

  /// <summary>Returns the developed size, encoding and capture count without decoding pixels.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var captures = HasselbladFffReader.ReadCaptures(header.ToArray());
      var sensor = captures[0].Header;
      var (width, height) = SensorRenderer.OutputSize(sensor);
      return new(width, height, 24, "RGB", sensor.Codec, captures.Sum(c => c.Shots));
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  /// <summary>Returns the number of individually stored captures.</summary>
  public static int ImageCount(HasselbladFffFile file) => file._captures.Sum(c => c.Shots);

  /// <summary>Reads the selected capture's unscaled sensor samples in stored raster order.</summary>
  public CameraRawSensor ReadSensor(int index = 0) {
    if (index < 0 || index >= ImageCount(this))
      throw new ArgumentOutOfRangeException(nameof(index));
    if (index == 0)
      return this._first;

    foreach (var capture in this._captures) {
      if (index < capture.Shots)
        return HasselbladFffReader.Decode(this._data, capture, index);
      index -= capture.Shots;
    }
    throw new ArgumentOutOfRangeException(nameof(index));
  }

  /// <summary>Develops the first stored capture to RGB24.</summary>
  public static RawImage ToRawImage(HasselbladFffFile file) => ToRawImage(file, 0);

  /// <summary>Develops the selected stored capture to RGB24.</summary>
  public static RawImage ToRawImage(HasselbladFffFile file, int index) {
    var (width, height, rgb) = SensorRenderer.Render(file.ReadSensor(index));
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
