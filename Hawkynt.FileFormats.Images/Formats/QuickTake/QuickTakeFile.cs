using System;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.QuickTake;

/// <summary>An Apple QuickTake 100 or 150 camera raw, including the reconstructed sensor mosaic.</summary>
[FormatMimeType("image/x-quicktake")]
[VerifiedBy(ConformanceOracle.None)] // Reader only; no writer oracle.
public readonly record struct QuickTakeFile : IImageFormatReader<QuickTakeFile>, IImageToRawImage<QuickTakeFile>, IImageInfoReader<QuickTakeFile> {

  static string IImageFormatMetadata<QuickTakeFile>.PrimaryExtension => ".qtk";
  static string[] IImageFormatMetadata<QuickTakeFile>.FileExtensions => [".qtk"];
  static QuickTakeFile IImageFormatReader<QuickTakeFile>.FromSpan(ReadOnlySpan<byte> data) => QuickTakeReader.FromSpan(data);

  /// <summary>True for supported QuickTake signatures; the 200 is a different format.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => QuickTakeReader.Claims(header);
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => QuickTakeReader.ReadInfo(header);

  public CameraRawSensor Sensor { get; init; }
  public int Model { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(QuickTakeFile file) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = PixelFormat.Rgb24,
    PixelData = file.PixelData[..],
  };
}
