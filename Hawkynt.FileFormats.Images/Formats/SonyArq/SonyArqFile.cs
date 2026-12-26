using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Dng;

namespace FileFormat.SonyArq;

/// <summary>A Sony ARQ pixel-shift composite: four (or sixteen) exposures merged into one full-colour raw.</summary>
/// <remarks>
/// Imaging Edge merges a pixel-shift burst into a TIFF/ARW-shaped file whose raw SubIFD holds four
/// 14-bit samples per pixel — red, green, green, blue, in that order on disk — uncompressed
/// (photometric 32892, LinearRaw). Every pixel saw every filter colour, so there is no mosaic to
/// interpolate. Black levels (Sony tag 0x7310), white balance (0x7313) and the white level and crop
/// (DNG tags) come from the same directory. Read-only: the issue puts the writer out of scope. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(20)]
[FormatMimeType("image/x-sony-arq")]
public sealed class SonyArqFile : IImageFormatReader<SonyArqFile>, IImageToRawImage<SonyArqFile>, IImageInfoReader<SonyArqFile> {

  internal const ushort TagSonyBlackLevel = 0x7310;
  internal const ushort TagSonyWbRggbLevels = 0x7313;
  internal const int PhotometricLinearRaw = 32892;

  static string IImageFormatMetadata<SonyArqFile>.PrimaryExtension => ".arq";
  static string[] IImageFormatMetadata<SonyArqFile>.FileExtensions => [".arq"];
  static SonyArqFile IImageFormatReader<SonyArqFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);

  /// <summary>
  /// The composite's samples exactly as stored: four per pixel in disk order red, green, green, blue
  /// (LibRaw swaps the last two and calls the result RGBG). Black levels are per channel in the same order.
  /// </summary>
  public CameraRawSensor Sensor { get; init; } = new();

  /// <summary>IFD0's Make, e.g. <c>SONY</c>.</summary>
  public string Make { get; init; } = "";

  /// <summary>IFD0's Model, e.g. <c>ILCE-7RM3</c>.</summary>
  public string Model { get; init; } = "";

  /// <summary>Sony's white balance levels (tag 0x7313) in R, G, G, B order, or empty.</summary>
  public IReadOnlyList<int> WhiteBalanceLevels { get; init; } = [];

  public int Width => this.Sensor.Crop.Width;

  public int Height => this.Sensor.Crop.Height;

  /// <summary>A Sony TIFF whose raw directory holds four uncompressed samples per pixel.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Find(header.ToArray(), strict: false) != null ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_Find(header.ToArray(), strict: false) is not { } found)
      return null;

    var raw = found.Raw;
    var sensor = _Header(raw, Math.Max(1, (int)raw.UInt(DngDirectory.TagImageWidth)), Math.Max(1, (int)raw.UInt(DngDirectory.TagImageLength)), []);
    var (_, _, width, height) = sensor.Crop;
    return new(width, height, 48, "RGB (pixel-shift composite)", sensor.Codec);
  }

  public static SonyArqFile FromSpan(ReadOnlySpan<byte> data) {
    var bytes = data.ToArray();
    if (_Find(bytes, strict: true) is not { } found)
      throw new InvalidDataException("Not a Sony ARQ: no Sony TIFF raw directory with four uncompressed samples per pixel.");

    var (make, raw) = found;
    var width = (int)raw.UInt(DngDirectory.TagImageWidth);
    var height = (int)raw.UInt(DngDirectory.TagImageLength);
    var offset = raw.UInt(DngDirectory.TagStripOffsets);
    var size = (long)width * height * 8;
    if (offset > bytes.Length || size > bytes.Length - offset)
      throw new InvalidDataException($"Sony ARQ states {width} x {height} x 4 samples at byte {offset}, more than the file holds.");

    var count = width * height * 4;
    var samples = new ushort[count];
    var source = bytes.AsSpan((int)offset, (int)size);
    if (raw.LittleEndian)
      for (var i = 0; i < count; ++i)
        samples[i] = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);
    else
      for (var i = 0; i < count; ++i)
        samples[i] = BinaryPrimitives.ReadUInt16BigEndian(source[(i * 2)..]);

    var levels = raw.UInts(TagSonyWbRggbLevels);
    return new() {
      Make = make,
      Model = _Ifd0(bytes)?.Ascii(DngDirectory.TagModel) ?? "",
      WhiteBalanceLevels = Array.ConvertAll(levels, static v => (int)v),
      Sensor = _Header(raw, width, height, samples),
    };
  }

  /// <summary>Develops the composite: no interpolation, the two greens averaged.</summary>
  public static RawImage ToRawImage(SonyArqFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var sensor = file.Sensor;
    var pixels = sensor.Width * sensor.Height;
    var rgb = new ushort[pixels * 3];
    for (var i = 0; i < pixels; ++i) {
      rgb[i * 3] = sensor.Samples[i * 4];
      rgb[i * 3 + 1] = (ushort)((sensor.Samples[i * 4 + 1] + sensor.Samples[i * 4 + 2] + 1) >> 1);
      rgb[i * 3 + 2] = sensor.Samples[i * 4 + 3];
    }

    var black = sensor.BlackLevels.Length >= 4
      ? new[] { sensor.BlackLevels[0], (sensor.BlackLevels[1] + sensor.BlackLevels[2] + 1) / 2, sensor.BlackLevels[3] }
      : new[] { sensor.BlackLevels.Length > 0 ? sensor.BlackLevels[0] : 0 };
    var linear = new CameraRawSensor {
      Width = sensor.Width,
      Height = sensor.Height,
      Channels = 3,
      Samples = rgb,
      BitsPerSample = sensor.BitsPerSample,
      BlackLevels = black,
      WhiteLevel = sensor.WhiteLevel,
      WhiteBalance = sensor.WhiteBalance,
      CropLeft = sensor.CropLeft,
      CropTop = sensor.CropTop,
      CropWidth = sensor.CropWidth,
      CropHeight = sensor.CropHeight,
      Codec = sensor.Codec,
    };
    var (width, height, pixelsRgb) = SensorRenderer.Render(linear);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixelsRgb };
  }

  private static DngDirectory? _Ifd0(byte[] data) {
    try {
      var all = DngDirectory.ReadAll(data);
      return all.Count > 0 ? all[0] : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>The Make and the raw directory, or null when this is not an ARQ.</summary>
  /// <remarks>LibRaw's test (tiff.cpp): make Sony, four samples per pixel, strip bytes = width × height × 8.</remarks>
  private static (string Make, DngDirectory Raw)? _Find(byte[] data, bool strict) {
    List<DngDirectory> all;
    try {
      all = DngDirectory.ReadAll(data);
    } catch (InvalidDataException) {
      return null;
    }

    if (all.Count == 0 || all.Exists(static d => d.Has(DngDirectory.TagDngVersion)))
      return null;

    var make = all[0].Ascii(DngDirectory.TagMake);
    if (!make.StartsWith("SONY", StringComparison.OrdinalIgnoreCase))
      return null;

    foreach (var directory in all) {
      if (directory.UInt(DngDirectory.TagSamplesPerPixel) != 4 || directory.UInt(DngDirectory.TagCompression, 1) != 1)
        continue;

      var width = directory.UInt(DngDirectory.TagImageWidth);
      var height = directory.UInt(DngDirectory.TagImageLength);
      var bits = directory.UInt(DngDirectory.TagBitsPerSample);
      if (width is 0 or > 65535 || height is 0 or > 65535 || bits is < 9 or > 16)
        continue;
      if (directory.Count(DngDirectory.TagStripOffsets) != 1)
        continue;
      if (strict && directory.UInt(DngDirectory.TagStripByteCounts) != (ulong)width * height * 8)
        continue;
      if (!strict && directory.Has(DngDirectory.TagStripByteCounts) && directory.UInt(DngDirectory.TagStripByteCounts) != (ulong)width * height * 8)
        continue;

      return (make, directory);
    }

    return null;
  }

  private static CameraRawSensor _Header(DngDirectory raw, int width, int height, ushort[] samples) {
    var bits = (int)raw.UInt(DngDirectory.TagBitsPerSample, 14);
    var black = raw.UInts(TagSonyBlackLevel);
    if (black.Length == 0)
      black = raw.UInts(DngDirectory.TagBlackLevel);
    var white = (int)raw.UInt(DngDirectory.TagWhiteLevel, (1u << bits) - 1);
    var levels = raw.UInts(TagSonyWbRggbLevels);
    float[]? balance = levels.Length >= 4 && levels[1] > 0
      ? [levels[0] / (float)levels[1], 1f, levels[3] / (float)levels[1]]
      : null;
    var origin = raw.UInts(DngDirectory.TagDefaultCropOrigin);
    var size = raw.UInts(DngDirectory.TagDefaultCropSize);
    return new() {
      Width = width,
      Height = height,
      Channels = 4,
      Samples = samples,
      BitsPerSample = bits,
      BlackLevels = black.Length >= 4 ? [(int)black[0], (int)black[1], (int)black[2], (int)black[3]] : black.Length > 0 ? [(int)black[0]] : [0],
      WhiteLevel = white,
      WhiteBalance = balance,
      CropLeft = origin.Length >= 2 ? (int)origin[0] : 0,
      CropTop = origin.Length >= 2 ? (int)origin[1] : 0,
      CropWidth = size.Length >= 2 ? (int)size[0] : 0,
      CropHeight = size.Length >= 2 ? (int)size[1] : 0,
      Codec = $"Sony ARQ uncompressed {bits}-bit RGGB",
    };
  }
}
