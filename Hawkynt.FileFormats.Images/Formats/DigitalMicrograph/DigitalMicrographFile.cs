using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DigitalMicrograph;

/// <summary>A Gatan DigitalMicrograph DM3 or DM4 file: a tag tree whose <c>ImageList</c> holds the data arrays.</summary>
/// <remarks>
/// <para>
/// <see cref="Root"/> is the whole tag tree with every value little-endian; <see cref="Images"/> are
/// the decoded <c>ImageList</c> entries. Every 2-D plane of every image that is not the thumbnail is a
/// page: a spectrum is a one-row page, a stack or spectrum image one page per plane.
/// </para>
/// <para>
/// uint8 and binary come out as Gray8 (binary scaled to 0/255), int8 as Gray8 offset by 128, int16
/// and uint16 as Gray16 (int16 offset by 32768), the wider integers and the floats as GrayF32 with
/// their values kept, complex data as the GrayF32 magnitude, and RGB/RGBA as Rgb24/Rgba32.
/// </para>
/// </remarks>
[FormatMimeType("application/x-dm3")]
public sealed class DigitalMicrographFile :
  IImageFormatReader<DigitalMicrographFile>, IImageToRawImage<DigitalMicrographFile>,
  IImageFromRawImage<DigitalMicrographFile>, IImageFormatWriter<DigitalMicrographFile>,
  IImageInfoReader<DigitalMicrographFile>, IMultiImageFileFormat<DigitalMicrographFile> {

  static string IImageFormatMetadata<DigitalMicrographFile>.PrimaryExtension => ".dm3";
  static string[] IImageFormatMetadata<DigitalMicrographFile>.FileExtensions => [".dm3", ".dm4"];
  static FormatCapability IImageFormatMetadata<DigitalMicrographFile>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<DigitalMicrographFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => DigitalMicrographReader.HasSignature(header) ? true : null;

  static DigitalMicrographFile IImageFormatReader<DigitalMicrographFile>.FromSpan(ReadOnlySpan<byte> data) => DigitalMicrographReader.FromSpan(data);
  static byte[] IImageFormatWriter<DigitalMicrographFile>.ToBytes(DigitalMicrographFile file) => DigitalMicrographWriter.ToBytes(file);

  /// <summary>3 for DM3 (32-bit sizes), 4 for DM4 (64-bit sizes and per-entry lengths).</summary>
  public int Version { get; init; } = 3;

  /// <summary>Whether the file's values were little-endian (byte-order flag 1).</summary>
  public bool WasLittleEndian { get; init; } = true;

  /// <summary>The root tag directory, values little-endian.</summary>
  public DigitalMicrographTag Root { get; init; } = new() { IsGroup = true };

  /// <summary>The <c>ImageList</c> entries that hold image data, in file order.</summary>
  public IReadOnlyList<DigitalMicrographImage> Images { get; init; } = [];

  public int Width => this.Images.Count > 0 ? this.Images[0].Width : 0;
  public int Height => this.Images.Count > 0 ? this.Images[0].Height : 0;

  /// <summary>Reads header-level facts; DigitalMicrograph keeps the dimensions after the data, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = DigitalMicrographReader.FromSpan(header);
      var main = _Main(file);
      return new(main.Width, main.Height, DigitalMicrographImage.BytesPerPixel(main.DataType) * 8,
        DigitalMicrographImage.NameOf(main.DataType), "none", ImageCount(file));
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  private static DigitalMicrographImage _Main(DigitalMicrographFile file) {
    foreach (var image in file.Images)
      if (!image.IsThumbnail)
        return image;
    return file.Images[0];
  }

  /// <summary>The images that are pages: every one but the thumbnail, unless the thumbnail is all there is.</summary>
  private static IEnumerable<DigitalMicrographImage> _Pages(DigitalMicrographFile file) {
    var any = false;
    foreach (var image in file.Images)
      if (!image.IsThumbnail) {
        any = true;
        yield return image;
      }

    if (!any && file.Images.Count > 0)
      yield return file.Images[0];
  }

  public static int ImageCount(DigitalMicrographFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = 0;
    foreach (var image in _Pages(file))
      count += image.Planes;
    return count;
  }

  public static RawImage ToRawImage(DigitalMicrographFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(DigitalMicrographFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var remaining = index;
    foreach (var image in _Pages(file)) {
      if (remaining >= 0 && remaining < image.Planes)
        return ToRawImage(image, remaining);
      remaining -= image.Planes;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"DigitalMicrograph file has {ImageCount(file)} pages.");
  }

  /// <summary>Converts one plane of one image to a picture.</summary>
  public static RawImage ToRawImage(DigitalMicrographImage image, int plane) {
    ArgumentNullException.ThrowIfNull(image);
    if (plane < 0 || plane >= image.Planes)
      throw new ArgumentOutOfRangeException(nameof(plane), plane, $"DigitalMicrograph image has {image.Planes} planes.");

    var width = image.Width;
    var height = image.Height;
    var pixels = checked(width * height);
    var size = DigitalMicrographImage.BytesPerPixel(image.DataType);
    if (size == 0)
      throw new NotSupportedException($"DigitalMicrograph image data type {DigitalMicrographImage.NameOf(image.DataType)} is not supported.");

    if (image.DataType is 27 or 28)
      return _PackedComplex(image, plane);

    var source = image.Samples.AsSpan(checked(plane * pixels * size), pixels * size);
    switch (image.DataType) {
      case 6:
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = source.ToArray() };
      case 14: {
        var output = new byte[pixels];
        for (var i = 0; i < pixels; ++i)
          output[i] = source[i] != 0 ? (byte)255 : (byte)0;
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = output };
      }
      case 9: {
        var output = new byte[pixels];
        for (var i = 0; i < pixels; ++i)
          output[i] = (byte)(source[i] ^ 0x80);
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = output };
      }
      case 1:
      case 10: {
        var output = new byte[pixels * 2];
        var signed = image.DataType == 1;
        for (var i = 0; i < pixels; ++i) {
          var value = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);
          BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(i * 2), signed ? (ushort)(value ^ 0x8000) : value);
        }

        return new() { Width = width, Height = height, Format = PixelFormat.Gray16, PixelData = output };
      }
      case 8:
      case 23: {
        // Stored as B, G, R, A bytes; the classic RGB type leaves the fourth byte unused.
        var alpha = image.DataType == 23 && _HasAlpha(source);
        var channels = alpha ? 4 : 3;
        var output = new byte[pixels * channels];
        for (var i = 0; i < pixels; ++i) {
          output[i * channels] = source[i * 4 + 2];
          output[i * channels + 1] = source[i * 4 + 1];
          output[i * channels + 2] = source[i * 4];
          if (alpha)
            output[i * channels + 3] = source[i * 4 + 3];
        }

        return new() { Width = width, Height = height, Format = alpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24, PixelData = output };
      }
      default: {
        var output = new byte[pixels * 4];
        for (var i = 0; i < pixels; ++i)
          BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(i * 4), (float)_Value(image.DataType, source.Slice(i * size, size)));
        return new() { Width = width, Height = height, Format = PixelFormat.GrayF32, PixelData = output };
      }
    }
  }

  /// <summary>RGBA thumbnails often leave alpha zero everywhere; only a varying, non-zero alpha is kept.</summary>
  private static bool _HasAlpha(ReadOnlySpan<byte> source) {
    for (var i = 3; i < source.Length; i += 4)
      if (source[i] != 0)
        return true;
    return false;
  }

  private static double _Value(int dataType, ReadOnlySpan<byte> sample) {
    switch (dataType) {
      case 2: return BinaryPrimitives.ReadSingleLittleEndian(sample);
      case 7: return BinaryPrimitives.ReadInt32LittleEndian(sample);
      case 11: return BinaryPrimitives.ReadUInt32LittleEndian(sample);
      case 12: return BinaryPrimitives.ReadDoubleLittleEndian(sample);
      case 3: {
        double re = BinaryPrimitives.ReadSingleLittleEndian(sample), im = BinaryPrimitives.ReadSingleLittleEndian(sample[4..]);
        return Math.Sqrt(re * re + im * im);
      }
      case 13: {
        double re = BinaryPrimitives.ReadDoubleLittleEndian(sample), im = BinaryPrimitives.ReadDoubleLittleEndian(sample[8..]);
        return Math.Sqrt(re * re + im * im);
      }
      default:
        throw new NotSupportedException($"DigitalMicrograph image data type {DigitalMicrographImage.NameOf(dataType)} is not supported.");
    }
  }

  /// <summary>
  /// The magnitude of a packed FFT (types 27/28): each stored row holds width / 2 + 1 complex values
  /// from the centre column outwards, and the other half of the row mirrors them (their conjugates
  /// have the same magnitude).
  /// </summary>
  private static RawImage _PackedComplex(DigitalMicrographImage image, int plane) {
    var width = image.Width;
    var height = image.Height;
    var packed = width / 2 + 1;
    var size = image.DataType == 27 ? 8 : 16;
    var centre = width / 2;
    var source = image.Samples.AsSpan(checked(plane * height * packed * size), height * packed * size);
    var output = new byte[checked(width * height * 4)];
    for (var y = 0; y < height; ++y)
      for (var k = 0; k < packed; ++k) {
        var magnitude = (float)_Value(image.DataType == 27 ? 3 : 13, source.Slice((y * packed + k) * size, size));
        if (centre - k >= 0)
          BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((y * width + centre - k) * 4), magnitude);
        if (k > 0 && centre + k < width)
          BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((y * width + centre + k) * 4), magnitude);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.GrayF32, PixelData = output };
  }

  /// <summary>Writes a picture as a one-image file, keeping grey precision.</summary>
  /// <remarks>
  /// Gray8 becomes uint8, Gray16 uint16, GrayF32 float32, and every colour picture the classic RGB
  /// type (alpha is not stored). Other grey formats are widened to 16 bits or 32-bit float.
  /// </remarks>
  public static DigitalMicrographFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var pixels = checked(image.Width * image.Height);
    int dataType;
    byte[] samples;
    switch (image.Format) {
      case PixelFormat.Gray8:
        dataType = 6;
        samples = image.PixelData.AsSpan(0, pixels).ToArray();
        break;
      case PixelFormat.Gray16:
      case PixelFormat.Gray10:
      case PixelFormat.GrayAlpha32: {
        var gray = image.EnsureFormat(PixelFormat.Gray16);
        dataType = 10;
        samples = new byte[pixels * 2];
        for (var i = 0; i < pixels; ++i)
          BinaryPrimitives.WriteUInt16LittleEndian(samples.AsSpan(i * 2), BinaryPrimitives.ReadUInt16BigEndian(gray.PixelData.AsSpan(i * 2)));
        break;
      }
      case PixelFormat.GrayF32:
      case PixelFormat.GrayF16:
      case PixelFormat.GrayAlphaF32:
      case PixelFormat.GrayAlphaF16:
        dataType = 2;
        samples = image.EnsureFormat(PixelFormat.GrayF32).PixelData.AsSpan(0, pixels * 4).ToArray();
        break;
      default: {
        var rgb = image.EnsureFormat(PixelFormat.Rgb24).PixelData;
        dataType = 8;
        samples = new byte[pixels * 4];
        for (var i = 0; i < pixels; ++i) {
          samples[i * 4] = rgb[i * 3 + 2];
          samples[i * 4 + 1] = rgb[i * 3 + 1];
          samples[i * 4 + 2] = rgb[i * 3];
        }

        break;
      }
    }

    var picture = new DigitalMicrographImage {
      DataType = dataType,
      Dimensions = [image.Width, image.Height],
      Samples = samples,
      Calibrations = [new(0, 1, string.Empty), new(0, 1, string.Empty)],
      Brightness = new(0, 1, string.Empty),
    };

    return new() { Version = 3, Root = DigitalMicrographWriter.BuildTree([picture]), Images = [picture] };
  }
}
