using System;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Dng;

namespace FileFormat.Gpr;

/// <summary>GoPro's DNG-based, VC-5-compressed Bayer raw image.</summary>
[FormatDetectionPriority(90)]
public sealed class GprFile : IImageFormatReader<GprFile>, IImageToRawImage<GprFile>, IImageFromRawImage<GprFile>, IImageFormatWriter<GprFile>, IImageInfoReader<GprFile> {
  private readonly DngFile _dng;

  private GprFile(DngFile dng) => this._dng = dng;

  static string IImageFormatMetadata<GprFile>.PrimaryExtension => ".gpr";
  static string[] IImageFormatMetadata<GprFile>.FileExtensions => [".gpr"];
  static bool? IImageFormatMetadata<GprFile>.MatchesSignature(ReadOnlySpan<byte> header) => _IsGpr(header);

  /// <summary>The linearised, undemosaiced sensor mosaic and its calibration.</summary>
  public CameraRawSensor Sensor => this._dng.Sensor!;
  public int Width => this._dng.Width;
  public int Height => this._dng.Height;
  public string CameraModel => this._dng.CameraModel;

  private static bool _IsGpr(ReadOnlySpan<byte> data) {
    if (data.Length < 14 || !((data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) ||
        (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42)))
      return false;
    try {
      var directories = DngDirectory.ReadAll(data.ToArray());
      return directories[0].Has(DngDirectory.TagDngVersion) &&
        DngRawDecoder.FindRaw(directories) is { } raw &&
        raw.UInt(DngDirectory.TagCompression) == DngRawDecoder.CompressionVc5 &&
        raw.UInt(DngDirectory.TagPhotometric) == (uint)DngPhotometric.Cfa;
    } catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      return false;
    }
  }

  /// <summary>Reads the full-resolution raw image, not its embedded JPEG preview.</summary>
  public static GprFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_IsGpr(data))
      throw new InvalidDataException("Not a GPR DNG with VC-5 compressed CFA data.");
    return new(DngReader.FromSpan(data));
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _IsGpr(header) ? DngReader.ReadImageInfo(header) : null;

  public static RawImage ToRawImage(GprFile file) => DngFile.ToRawImage(file._dng);

  /// <summary>Encodes the sensor with the lossy GPR Bayer compression.</summary>
  public static GprFile FromSensor(CameraRawSensor sensor, string cameraModel = "") {
    ArgumentNullException.ThrowIfNull(sensor);
    if (sensor.Channels != 1 || sensor.CfaWidth != 2 || sensor.CfaHeight != 2 || !GprVc5.SupportsPattern(sensor.CfaPattern))
      throw new NotSupportedException("GPR requires an RGGB or GBRG Bayer sensor.");
    if (sensor.Width <= 0 || sensor.Height <= 0 || (long)sensor.Width * sensor.Height > 64L * 1024 * 1024 ||
        (long)sensor.Width * sensor.Height != sensor.Samples.Length)
      throw new ArgumentException("Invalid GPR sensor dimensions or sample count.", nameof(sensor));
    return new(DngFile.FromSensor(sensor, DngCompression.Vc5, cameraModel));
  }

  /// <summary>Preserves CFA input; ordinary pictures are converted into a synthetic Bayer mosaic.</summary>
  public static GprFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Format == PixelFormat.Cfa16)
      return FromSensor(DngFile.FromRawImage(image).Sensor ??
        throw new ArgumentException("GPR CFA16 input requires Bayer phase and bit depth.", nameof(image)));

    if (image.Width <= 0 || image.Height <= 0 || (long)image.Width * image.Height > 64L * 1024 * 1024)
      throw new ArgumentException("Invalid GPR picture dimensions.", nameof(image));
    var rgb = image.EnsureAnyFormat(PixelFormat.Rgb24);
    var samples = new ushort[image.Width * image.Height];
    byte[] pattern = [0, 1, 1, 2];
    for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x) {
        var i = y * image.Width + x;
        var encoded = rgb.PixelData[3 * i + pattern[(y & 1) * 2 + (x & 1)]] / 255.0;
        var linear = encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
        samples[i] = (ushort)Math.Round(linear * 4095);
      }
    return FromSensor(new() {
      Width = image.Width, Height = image.Height, Samples = samples, BitsPerSample = 12,
      CfaWidth = 2, CfaHeight = 2, CfaPattern = pattern, WhiteLevel = 4095,
    }, "Synthetic Bayer");
  }

  public static byte[] ToBytes(GprFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return DngWriter.ToBytes(file._dng);
  }
}
