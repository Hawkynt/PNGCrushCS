using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.MetaMorphStk;

/// <summary>A MetaMorph stack (.stk): a TIFF of one directory whose UIC tags say how many planes follow the first.</summary>
/// <remarks>
/// Universal Imaging's MetaMorph keeps a stack of planes (a Z series, a time series or both) as one TIFF directory: a
/// plain TIFF reader sees the first plane only. The UIC2 tag holds a row of six numbers per plane, so its count is the
/// number of planes; the planes follow one another, uncompressed. UIC1 and UIC4 carry MetaMorph's own tags
/// (calibration, name, stage positions …), UIC3 the wavelength of each plane, and the image description the
/// description of each plane, separated by zero bytes. See SPEC.md.
/// <para/>
/// Every plane is an image. 8 and 16 bits are shown as they are, floating-point samples as they are; 32-bit whole
/// numbers are spread over 16 bits between the lowest and the highest of the whole stack.
/// </remarks>
[FormatDetectionPriority(20)]
public sealed class MetaMorphStkFile :
  IImageFormatReader<MetaMorphStkFile>, IImageToRawImage<MetaMorphStkFile>, IImageFromRawImage<MetaMorphStkFile>,
  IImageFormatWriter<MetaMorphStkFile>, IMultiImageFileFormat<MetaMorphStkFile> {

  static string IImageFormatMetadata<MetaMorphStkFile>.PrimaryExtension => ".stk";
  static string[] IImageFormatMetadata<MetaMorphStkFile>.FileExtensions => [".stk"];
  static FormatCapability IImageFormatMetadata<MetaMorphStkFile>.Capabilities => FormatCapability.MultiImage;
  static MetaMorphStkFile IImageFormatReader<MetaMorphStkFile>.FromSpan(ReadOnlySpan<byte> data) => MetaMorphStkReader.FromSpan(data);
  static byte[] IImageFormatWriter<MetaMorphStkFile>.ToBytes(MetaMorphStkFile file) => MetaMorphStkWriter.ToBytes(file);

  /// <summary>Claims a little-endian TIFF whose first directory has a UIC1 tag.</summary>
  static bool? IImageFormatMetadata<MetaMorphStkFile>.MatchesSignature(ReadOnlySpan<byte> header) => MetaMorphStkReader.Claims(header);

  /// <summary>How many pixels a row has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows a plane has.</summary>
  public int Height { get; init; }

  /// <summary>1 for grey, 3 for RGB.</summary>
  public int SamplesPerPixel { get; init; } = 1;

  /// <summary>8, 16 or 32.</summary>
  public int BitsPerSample { get; init; } = 8;

  /// <summary>The TIFF sample format: 1 unsigned, 2 signed, 3 floating-point.</summary>
  public int SampleFormat { get; init; } = 1;

  /// <summary>Whether a grey plane has white at 0 (photometric interpretation 0).</summary>
  public bool IsWhiteZero { get; init; }

  /// <summary>The samples of each plane, as the file has them: little-endian, row after row.</summary>
  public IReadOnlyList<byte[]> Planes { get; init; } = [];

  /// <summary>What UIC2 and UIC3 say about each plane, as many as there are planes.</summary>
  public IReadOnlyList<MetaMorphStkPlane> PlaneInfos { get; init; } = [];

  /// <summary>Whether the file has a UIC3 tag with the wavelength of each plane; the writer always writes one.</summary>
  public bool HasWavelengths { get; init; }

  /// <summary>The tags of the UIC1 list, in its order.</summary>
  public IReadOnlyList<MetaMorphStkTag> Tags { get; init; } = [];

  /// <summary>The tags of the UIC4 list, in its order; they override UIC1 tags of the same number.</summary>
  public IReadOnlyList<MetaMorphStkTag> PlaneTags { get; init; } = [];

  /// <summary>The description of each plane, from the image description; may be fewer than the planes.</summary>
  public IReadOnlyList<string> Descriptions { get; init; } = [];

  /// <summary>The tag of a number, UIC4 before UIC1, as tifffile has it; <c>null</c> without one.</summary>
  public MetaMorphStkTag? Tag(int id) => this.PlaneTags.LastOrDefault(t => t.Id == id) ?? this.Tags.LastOrDefault(t => t.Id == id);

  /// <summary>The stack's name, or an empty text.</summary>
  public string Name => this.Tag(MetaMorphStkTag.Name)?.Text ?? string.Empty;

  /// <summary>The unit of the calibration, or an empty text.</summary>
  public string CalibrationUnits => this.Tag(MetaMorphStkTag.CalibrationUnits)?.Text ?? string.Empty;

  /// <summary>How wide a pixel is in <see cref="CalibrationUnits"/>, <c>NaN</c> without a calibration.</summary>
  public double XCalibration => this.Tag(MetaMorphStkTag.XCalibration)?.Fraction ?? double.NaN;

  /// <summary>How high a pixel is in <see cref="CalibrationUnits"/>, <c>NaN</c> without a calibration.</summary>
  public double YCalibration => this.Tag(MetaMorphStkTag.YCalibration)?.Fraction ?? double.NaN;

  private (double Lowest, double Highest)? _range;

  public static int ImageCount(MetaMorphStkFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Planes.Count;
  }

  /// <summary>Draws the first plane.</summary>
  public static RawImage ToRawImage(MetaMorphStkFile file) => ToRawImage(file, 0);

  /// <summary>Draws a plane.</summary>
  public static RawImage ToRawImage(MetaMorphStkFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Planes.Count);

    var plane = file.Planes[index];
    var isGrey = file.SamplesPerPixel == 1;
    var count = checked(file.Width * file.Height * file.SamplesPerPixel);
    switch (file.BitsPerSample) {
      case 8: {
        var pixels = plane[..count];
        if (file.IsWhiteZero)
          for (var i = 0; i < pixels.Length; ++i)
            pixels[i] = (byte)~pixels[i];
        else if (file.SampleFormat == 2)
          for (var i = 0; i < pixels.Length; ++i)
            pixels[i] ^= 0x80;

        return _Image(file, isGrey ? PixelFormat.Gray8 : PixelFormat.Rgb24, pixels);
      }
      case 16: {
        var pixels = new byte[count * 2];
        var flip = file.IsWhiteZero ? (ushort)0xFFFF : file.SampleFormat == 2 ? (ushort)0x8000 : (ushort)0;
        for (var i = 0; i < count; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(plane.AsSpan(i * 2)) ^ flip));

        return _Image(file, isGrey ? PixelFormat.Gray16 : PixelFormat.Rgb48, pixels);
      }
      default: {
        if (file.SampleFormat == 3)
          return _Image(file, isGrey ? PixelFormat.GrayF32 : PixelFormat.RgbF32, plane[..(count * 4)]);

        var (lowest, highest) = file._range ??= _Range(file);
        var pixels = new byte[count * 2];
        for (var i = 0; i < count; ++i) {
          var value = _Whole(plane, i, file.SampleFormat);
          var word = highest <= lowest ? 0 : Math.Round((value - lowest) / (highest - lowest) * ushort.MaxValue);
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), (ushort)word);
        }

        return _Image(file, isGrey ? PixelFormat.Gray16 : PixelFormat.Rgb48, pixels);
      }
    }
  }

  private static double _Whole(byte[] plane, int index, int sampleFormat)
    => sampleFormat == 2 ? BinaryPrimitives.ReadInt32LittleEndian(plane.AsSpan(index * 4)) : BinaryPrimitives.ReadUInt32LittleEndian(plane.AsSpan(index * 4));

  private static (double, double) _Range(MetaMorphStkFile file) {
    var lowest = double.PositiveInfinity;
    var highest = double.NegativeInfinity;
    foreach (var plane in file.Planes)
      for (var i = 0; i < plane.Length / 4; ++i) {
        var value = _Whole(plane, i, file.SampleFormat);
        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }

    return lowest > highest ? (0, 0) : (lowest, highest);
  }

  private static RawImage _Image(MetaMorphStkFile file, PixelFormat format, byte[] pixels) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = format,
    PixelData = pixels,
  };

  /// <summary>Makes a stack of one plane from a picture.</summary>
  /// <remarks>
  /// 8-bit grey stays 8-bit grey and deeper grey becomes 16-bit; colour becomes RGB of 8 or 16 bits, floating-point
  /// samples 32-bit floating-point. Transparency is dropped.
  /// </remarks>
  public static MetaMorphStkFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a stack of pictures of one size, a plane each, laid out as the first one is.</summary>
  public static MetaMorphStkFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("A stack needs at least one picture.", nameof(images));

    var first = images[0];
    if (first.Width < 1 || first.Height < 1)
      throw new ArgumentException("A stack needs pictures of at least one pixel.", nameof(images));

    var isGrey = first.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32 or PixelFormat.Gray10;
    var (bits, sampleFormat, target) = first.IsFloatingPoint ? (32, 3, isGrey ? PixelFormat.GrayF32 : PixelFormat.RgbF32)
      : RawPixelFormats.Get(first.Format).ComponentBitDepth > 8 && !first.IsIndexed ? (16, 1, isGrey ? PixelFormat.Gray16 : PixelFormat.Rgb48)
      : (8, 1, isGrey ? PixelFormat.Gray8 : PixelFormat.Rgb24);
    var samples = isGrey ? 1 : 3;
    var planeBytes = checked(first.Width * first.Height * samples * bits / 8);

    var planes = new byte[images.Count][];
    for (var p = 0; p < images.Count; ++p) {
      var image = images[p] ?? throw new ArgumentException("A picture is missing.", nameof(images));
      if (image.Width != first.Width || image.Height != first.Height)
        throw new ArgumentException("The planes of a stack are all of one size.", nameof(images));

      var plane = image.EnsureFormat(target).PixelData[..planeBytes];
      if (bits == 16)
        for (var i = 0; i < plane.Length; i += 2)
          (plane[i], plane[i + 1]) = (plane[i + 1], plane[i]);

      planes[p] = plane;
    }

    return new() {
      Width = first.Width,
      Height = first.Height,
      SamplesPerPixel = samples,
      BitsPerSample = bits,
      SampleFormat = sampleFormat,
      Planes = planes,
      PlaneInfos = Enumerable.Repeat(new MetaMorphStkPlane(0, 1, MetaMorphStkWriter.Epoch, 0, MetaMorphStkWriter.Epoch, 0), planes.Length).ToArray(),
      Tags = [MetaMorphStkTag.OfInteger(MetaMorphStkTag.AutoScale, 0)],
    };
  }
}
