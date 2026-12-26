using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xisf;

/// <summary>A monolithic XISF 1.0 unit (PixInsight's Extensible Image Serialization Format).</summary>
/// <remarks>
/// <para>
/// Every <c>Image</c> element keeps its exact samples in <see cref="XisfImage.Samples"/>. Each 2-D
/// plane of each image is one page: an ordinary picture is one page, a volume one page per z-slice.
/// Thumbnails are not pages; they stay on their image.
/// </para>
/// <para>
/// A page is grey, grey with alpha, RGB or RGBA. UInt8 and UInt16 images in their default range come
/// out at eight or sixteen bits. Everything else (UInt32, UInt64, Float32, Float64, and integer
/// images with explicit <c>bounds</c>) comes out as 32-bit float mapped from the representable range
/// to 0..1. Complex images show the magnitude of each sample, unscaled. CIE L*a*b* images are read
/// but not converted to a picture.
/// </para>
/// </remarks>
[FormatMagicBytes([0x58, 0x49, 0x53, 0x46, 0x30, 0x31, 0x30, 0x30])]
[FormatMimeType("image/x-xisf")]
public sealed class XisfFile :
  IImageFormatReader<XisfFile>, IImageToRawImage<XisfFile>,
  IImageFromRawImage<XisfFile>, IImageFormatWriter<XisfFile>,
  IImageInfoReader<XisfFile>, IMultiImageFileFormat<XisfFile> {

  static string IImageFormatMetadata<XisfFile>.PrimaryExtension => ".xisf";
  static string[] IImageFormatMetadata<XisfFile>.FileExtensions => [".xisf"];
  static FormatCapability IImageFormatMetadata<XisfFile>.Capabilities => FormatCapability.MultiImage;

  static XisfFile IImageFormatReader<XisfFile>.FromSpan(ReadOnlySpan<byte> data) => XisfReader.FromSpan(data);
  static byte[] IImageFormatWriter<XisfFile>.ToBytes(XisfFile file) => XisfWriter.ToBytes(file);

  /// <summary>The unit's images, in header order.</summary>
  public IReadOnlyList<XisfImage> Images { get; init; } = [];

  /// <summary>The properties of the unit's <c>Metadata</c> element.</summary>
  public IReadOnlyList<XisfProperty> UnitProperties { get; init; } = [];

  /// <summary>How <see cref="XisfWriter"/> compresses attached blocks.</summary>
  public XisfCompression Compression { get; init; } = XisfCompression.ZlibShuffled;

  /// <summary>Whether <see cref="XisfWriter"/> stores a SHA-1 checksum with every attached block.</summary>
  public bool WriteChecksums { get; init; } = true;

  public int Width => this.Images.Count > 0 ? this.Images[0].Width : 0;
  public int Height => this.Images.Count > 0 ? this.Images[0].Height : 0;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var root = XisfReader.ParseHeader(header);
      var pages = 0;
      ImageInfo? first = null;
      foreach (var element in root.Elements()) {
        if (element.Name.LocalName != "Image")
          continue;

        var (dimensions, channels, format, _) = XisfReader.Describe(element);
        var planes = 1;
        for (var i = 2; i < dimensions.Length; ++i)
          planes *= dimensions[i];
        pages += planes;
        first ??= new(
          dimensions[0],
          dimensions[1],
          channels * XisfImage.SizeOf(format) * 8,
          $"{XisfReader.ColorSpaceOf(element)} {format}",
          ((string?)element.Attribute("compression"))?.Split(':')[0] ?? "none");
      }

      return first is { } info ? info with { FrameCount = pages } : null;
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(XisfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = 0;
    foreach (var image in file.Images)
      count += image.Planes;
    return count;
  }

  public static RawImage ToRawImage(XisfFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(XisfFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var remaining = index;
    foreach (var image in file.Images) {
      if (remaining < image.Planes && remaining >= 0)
        return ToRawImage(image, remaining);
      remaining -= image.Planes;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"XISF unit has {ImageCount(file)} pages.");
  }

  /// <summary>Converts one plane of one image (or a thumbnail) to a picture.</summary>
  public static RawImage ToRawImage(XisfImage image, int plane) {
    ArgumentNullException.ThrowIfNull(image);
    if (plane < 0 || plane >= image.Planes)
      throw new ArgumentOutOfRangeException(nameof(plane), plane, $"XISF image has {image.Planes} planes.");
    if (image.ColorSpace == XisfColorSpace.CIELab)
      throw new NotSupportedException("XISF CIE L*a*b* images are read, but their conversion to RGB (XISF annex B) is not implemented.");

    var width = image.Width;
    var height = image.Height;
    var pixels = checked(width * height);
    var nominal = image.NominalChannels;
    var alpha = image.Channels > nominal;
    var shown = nominal + (alpha ? 1 : 0);
    var native = image.Bounds == null && image.SampleFormat is XisfSampleFormat.UInt8 or XisfSampleFormat.UInt16;
    var size = image.SampleSize;
    if (image.Samples.LongLength < (long)pixels * image.Planes * image.Channels * size)
      throw new InvalidDataException("XISF image holds fewer samples than its geometry requires.");

    PixelFormat format;
    int outSize;
    if (native && image.SampleFormat == XisfSampleFormat.UInt8) {
      format = shown switch { 1 => PixelFormat.Gray8, 2 => PixelFormat.GrayAlpha16, 3 => PixelFormat.Rgb24, _ => PixelFormat.Rgba32 };
      outSize = 1;
    } else if (native) {
      format = shown switch { 1 => PixelFormat.Gray16, 2 => PixelFormat.GrayAlpha32, 3 => PixelFormat.Rgb48, _ => PixelFormat.Rgba64 };
      outSize = 2;
    } else {
      format = shown switch { 1 => PixelFormat.GrayF32, 2 => PixelFormat.GrayAlphaF32, 3 => PixelFormat.RgbF32, _ => PixelFormat.RgbaF32 };
      outSize = 4;
    }

    var (lower, upper) = image.Bounds ?? (0d, _DefaultUpper(image.SampleFormat));
    var scale = upper != lower ? 1d / (upper - lower) : 1d;
    var complex = image.SampleFormat is XisfSampleFormat.Complex32 or XisfSampleFormat.Complex64;
    var samples = image.Samples.AsSpan();
    var output = new byte[checked(pixels * shown * outSize)];
    var planes = image.Planes;
    for (var c = 0; c < shown; ++c)
      for (var p = 0; p < pixels; ++p) {
        long at = image.PixelStorage == XisfPixelStorage.Planar
          ? ((long)c * planes + plane) * pixels + p
          : ((long)plane * pixels + p) * image.Channels + c;
        var sample = samples.Slice(checked((int)(at * size)), size);
        var target = output.AsSpan((p * shown + c) * outSize, outSize);
        switch (image.SampleFormat) {
          case XisfSampleFormat.UInt8 when native:
            target[0] = sample[0];
            break;
          case XisfSampleFormat.UInt16 when native:
            BinaryPrimitives.WriteUInt16BigEndian(target, BinaryPrimitives.ReadUInt16LittleEndian(sample));
            break;
          default:
            var value = _Value(image.SampleFormat, sample);
            BinaryPrimitives.WriteSingleLittleEndian(target, (float)(complex ? value : (value - lower) * scale));
            break;
        }
      }

    return new() {
      Width = width,
      Height = height,
      Format = format,
      PixelData = output,
      Metadata = image.IccProfile is { } icc ? new() { IccProfile = icc } : null,
    };
  }

  private static double _DefaultUpper(XisfSampleFormat format) => format switch {
    XisfSampleFormat.UInt8 => byte.MaxValue,
    XisfSampleFormat.UInt16 => ushort.MaxValue,
    XisfSampleFormat.UInt32 => uint.MaxValue,
    XisfSampleFormat.UInt64 => ulong.MaxValue,
    _ => 1,
  };

  private static double _Value(XisfSampleFormat format, ReadOnlySpan<byte> sample) {
    switch (format) {
      case XisfSampleFormat.UInt8: return sample[0];
      case XisfSampleFormat.UInt16: return BinaryPrimitives.ReadUInt16LittleEndian(sample);
      case XisfSampleFormat.UInt32: return BinaryPrimitives.ReadUInt32LittleEndian(sample);
      case XisfSampleFormat.UInt64: return BinaryPrimitives.ReadUInt64LittleEndian(sample);
      case XisfSampleFormat.Float32: return BinaryPrimitives.ReadSingleLittleEndian(sample);
      case XisfSampleFormat.Float64: return BinaryPrimitives.ReadDoubleLittleEndian(sample);
      case XisfSampleFormat.Complex32: {
        double re = BinaryPrimitives.ReadSingleLittleEndian(sample), im = BinaryPrimitives.ReadSingleLittleEndian(sample[4..]);
        return Math.Sqrt(re * re + im * im);
      }
      default: {
        double re = BinaryPrimitives.ReadDoubleLittleEndian(sample), im = BinaryPrimitives.ReadDoubleLittleEndian(sample[8..]);
        return Math.Sqrt(re * re + im * im);
      }
    }
  }

  /// <summary>Writes a picture as one planar image, keeping its precision, its channels and its ICC profile.</summary>
  /// <remarks>
  /// Eight- and sixteen-bit grey, grey+alpha, RGB and RGBA stay UInt8/UInt16; the float formats
  /// become Float32 with bounds 0:1 (half floats are widened). Anything else (indexed, packed, YUV)
  /// is written as eight-bit RGB, or RGBA when it has alpha.
  /// </remarks>
  public static XisfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    var (source, sampleFormat, channels, color) = image.Format switch {
      PixelFormat.Gray8 => (image, XisfSampleFormat.UInt8, 1, XisfColorSpace.Gray),
      PixelFormat.GrayAlpha16 => (image, XisfSampleFormat.UInt8, 2, XisfColorSpace.Gray),
      PixelFormat.Gray16 or PixelFormat.Gray10 => (image.EnsureFormat(PixelFormat.Gray16), XisfSampleFormat.UInt16, 1, XisfColorSpace.Gray),
      PixelFormat.GrayAlpha32 => (image, XisfSampleFormat.UInt16, 2, XisfColorSpace.Gray),
      PixelFormat.Rgb48 => (image, XisfSampleFormat.UInt16, 3, XisfColorSpace.RGB),
      PixelFormat.Rgba64 => (image, XisfSampleFormat.UInt16, 4, XisfColorSpace.RGB),
      PixelFormat.GrayF32 => (image, XisfSampleFormat.Float32, 1, XisfColorSpace.Gray),
      PixelFormat.GrayF16 => (image.EnsureFormat(PixelFormat.GrayF32), XisfSampleFormat.Float32, 1, XisfColorSpace.Gray),
      PixelFormat.GrayAlphaF32 => (image, XisfSampleFormat.Float32, 2, XisfColorSpace.Gray),
      PixelFormat.GrayAlphaF16 => (image.EnsureFormat(PixelFormat.GrayAlphaF32), XisfSampleFormat.Float32, 2, XisfColorSpace.Gray),
      PixelFormat.RgbF32 => (image, XisfSampleFormat.Float32, 3, XisfColorSpace.RGB),
      PixelFormat.RgbF16 => (image.EnsureFormat(PixelFormat.RgbF32), XisfSampleFormat.Float32, 3, XisfColorSpace.RGB),
      PixelFormat.RgbaF32 => (image, XisfSampleFormat.Float32, 4, XisfColorSpace.RGB),
      PixelFormat.RgbaF16 => (image.EnsureFormat(PixelFormat.RgbaF32), XisfSampleFormat.Float32, 4, XisfColorSpace.RGB),
      _ when image.HasAlpha => (image.EnsureFormat(PixelFormat.Rgba32), XisfSampleFormat.UInt8, 4, XisfColorSpace.RGB),
      _ => (image.EnsureFormat(PixelFormat.Rgb24), XisfSampleFormat.UInt8, 3, XisfColorSpace.RGB),
    };

    var pixels = checked(image.Width * image.Height);
    var size = XisfImage.SizeOf(sampleFormat);
    var samples = new byte[checked(pixels * channels * size)];
    var interleaved = source.PixelData.AsSpan();
    for (var p = 0; p < pixels; ++p)
      for (var c = 0; c < channels; ++c) {
        var from = interleaved.Slice((p * channels + c) * size, size);
        var to = samples.AsSpan((c * pixels + p) * size, size);
        if (sampleFormat == XisfSampleFormat.UInt16)
          BinaryPrimitives.WriteUInt16LittleEndian(to, BinaryPrimitives.ReadUInt16BigEndian(from));
        else
          from.CopyTo(to);
      }

    return new() {
      Images = [
        new() {
          Dimensions = [image.Width, image.Height],
          Channels = channels,
          SampleFormat = sampleFormat,
          ColorSpace = color,
          PixelStorage = XisfPixelStorage.Planar,
          Bounds = sampleFormat == XisfSampleFormat.Float32 ? (0, 1) : null,
          Samples = samples,
          IccProfile = image.Metadata?.IccProfile,
        },
      ],
    };
  }
}
