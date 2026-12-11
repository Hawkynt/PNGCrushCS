using System;
using System.Buffers.Binary;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.Dng;

/// <summary>In-memory representation of a DNG (Adobe Digital Negative) image.</summary>
[VerifiedBy(ConformanceOracle.XnView, ConformanceOracle.FFmpeg)]
public sealed class DngFile : IImageFormatReader<DngFile>, IImageToRawImage<DngFile>, IImageFromRawImage<DngFile>, IImageFormatWriter<DngFile>, IImageInfoReader<DngFile> {

  static string IImageFormatMetadata<DngFile>.PrimaryExtension => ".dng";
  static string[] IImageFormatMetadata<DngFile>.FileExtensions => [".dng"];
  static DngFile IImageFormatReader<DngFile>.FromSpan(ReadOnlySpan<byte> data) => DngReader.FromSpan(data);
  static byte[] IImageFormatWriter<DngFile>.ToBytes(DngFile file) => DngWriter.ToBytes(file);

  /// <summary>A TIFF whose first directory carries DNGVersion, which the specification requires there.</summary>
  /// <remarks>Only a header long enough to hold the first directory can tell; a shorter one is left to TIFF.</remarks>
  static bool? IImageFormatMetadata<DngFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 8)
      return null;

    bool little;
    if (header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0)
      little = true;
    else if (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0 && header[3] == 0x2A)
      little = false;
    else
      return null;

    var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) : BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
    if (offset < 8 || offset > header.Length - 2)
      return null;

    var count = little ? BinaryPrimitives.ReadUInt16LittleEndian(header[(int)offset..]) : BinaryPrimitives.ReadUInt16BigEndian(header[(int)offset..]);
    for (var i = 0; i < count; ++i) {
      var at = (int)offset + 2 + i * 12;
      if (at + 2 > header.Length)
        return null;
      var tag = little ? BinaryPrimitives.ReadUInt16LittleEndian(header[at..]) : BinaryPrimitives.ReadUInt16BigEndian(header[at..]);
      if (tag == DngDirectory.TagDngVersion)
        return true;
    }
    return null;
  }

  /// <summary>The developed picture's size and the raw encoding, from the directories alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => DngReader.ReadImageInfo(header);

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Bits per sample (typically 8 or 16).</summary>
  public int BitsPerSample { get; init; } = 8;

  /// <summary>Number of samples (channels) per pixel (1=Gray, 3=RGB).</summary>
  public int SamplesPerPixel { get; init; } = 3;

  /// <summary>Raw pixel data in interleaved channel order.</summary>
  public byte[] PixelData { get; init; } = [];

  /// <summary>DNG version bytes, e.g. [1,4,0,0].</summary>
  public byte[] DngVersion { get; init; } = [1, 4, 0, 0];

  /// <summary>Unique camera model string.</summary>
  public string CameraModel { get; init; } = "";

  /// <summary>Photometric interpretation of the image data.</summary>
  public DngPhotometric Photometric { get; init; }

  /// <summary>
  /// The raw image's sensor data (a colour-filter mosaic or LinearRaw samples), or <c>null</c> for
  /// a DNG whose main image is a plain RGB or grey picture. <see cref="PixelData"/> is then the
  /// developed picture. When set, <see cref="DngWriter"/> writes this raw image rather than the picture.
  /// </summary>
  public CameraRawSensor? Sensor { get; init; }

  /// <summary>How <see cref="DngWriter"/> stores <see cref="Sensor"/>.</summary>
  public DngCompression Compression { get; init; } = DngCompression.LosslessJpeg;

  /// <summary>The TIFF compression the raw image was read from (1, 7, 8, 34892, 52546), or 0 when not read from a file.</summary>
  public int SourceCompression { get; init; }

  /// <summary>The camera profile's name (ProfileName), where the file states one.</summary>
  public string ProfileName { get; init; } = "";

  /// <summary>Everything the reader found about the raw image, for developing it with its opcode lists.</summary>
  internal DngRawInfo? RawInfo { get; init; }

  public static RawImage ToRawImage(DngFile file) {
    ArgumentNullException.ThrowIfNull(file);

    // A sensor handed in without a picture beside it is developed on demand.
    if (file.Sensor != null && file.PixelData.Length == 0) {
      var (w, h, rgb) = file.RawInfo != null ? DngRenderer.Render(file.RawInfo) : SensorRenderer.Render(file.Sensor);
      return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
    }

    var format = file.SamplesPerPixel switch {
      1 when file.BitsPerSample == 8 => PixelFormat.Gray8,
      3 when file.BitsPerSample == 8 => PixelFormat.Rgb24,
      _ => throw new NotSupportedException($"DNG with {file.SamplesPerPixel} samples and {file.BitsPerSample} bits/sample is not supported for RawImage conversion.")
    };

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = format,
      PixelData = file.PixelData[..],
    };
  }

  public static DngFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    // A sensor mosaic stays a mosaic: it becomes a colour-filter DNG rather than a picture.
    if (image.Format == PixelFormat.Cfa16 && image.CfaInfo is { } cfa)
      return FromSensor(_SensorFromCfa16(image, cfa));
    image = image.EnsureAnyFormat(PixelFormat.Rgb24, PixelFormat.Gray8);
    var (samplesPerPixel, bitsPerSample, photometric) = image.Format switch {
      PixelFormat.Gray8 => (1, 8, DngPhotometric.BlackIsZero),
      PixelFormat.Rgb24 => (3, 8, DngPhotometric.Rgb),
      _ => throw new ArgumentException($"Pixel format {image.Format} is not supported by DNG.", nameof(image))
    };

    return new() {
      Width = image.Width,
      Height = image.Height,
      SamplesPerPixel = samplesPerPixel,
      BitsPerSample = bitsPerSample,
      Photometric = photometric,
      PixelData = image.PixelData[..],
    };
  }

  /// <summary>A DNG holding a sensor's raw image, developed for <see cref="PixelData"/>.</summary>
  public static DngFile FromSensor(CameraRawSensor sensor, DngCompression compression = DngCompression.LosslessJpeg, string cameraModel = "") {
    ArgumentNullException.ThrowIfNull(sensor);
    var (width, height, rgb) = SensorRenderer.Render(sensor);
    return new() {
      Width = width,
      Height = height,
      BitsPerSample = 8,
      SamplesPerPixel = 3,
      PixelData = rgb,
      CameraModel = cameraModel,
      Photometric = sensor.Channels == 1 ? DngPhotometric.Cfa : DngPhotometric.LinearRaw,
      Sensor = sensor,
      Compression = compression,
    };
  }

  /// <summary>The mosaic a <see cref="PixelFormat.Cfa16"/> picture holds, as sensor data.</summary>
  private static CameraRawSensor _SensorFromCfa16(RawImage image, RawCfaInfo cfa) {
    var samples = new ushort[image.Width * image.Height];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (ushort)(image.PixelData[i * 2] | image.PixelData[i * 2 + 1] << 8);

    byte[] pattern = cfa.Pattern switch {
      RawCfaPattern.Rggb => [0, 1, 1, 2],
      RawCfaPattern.Grbg => [1, 0, 2, 1],
      RawCfaPattern.Gbrg => [1, 2, 0, 1],
      _ => [2, 1, 1, 0],
    };

    return new() {
      Width = image.Width,
      Height = image.Height,
      Samples = samples,
      BitsPerSample = cfa.BitDepth,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = pattern,
      WhiteLevel = (1 << cfa.BitDepth) - 1,
      Codec = "Cfa16",
    };
  }
}
