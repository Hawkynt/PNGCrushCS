using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Stj;

/// <summary>An STJ stereoscopic image: a side-by-side stereo pair in one baseline JPEG.</summary>
/// <remarks>
/// The left view fills the left half and the right view the right half; an APP5 segment holding
/// <c>3Dpic</c> 0x00 is all that tells it from a plain JPEG. Pages: the stored side-by-side picture,
/// then the left and right halves as stored. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(50)]
[FormatMimeType("image/x-stj")]
public sealed class StjFile :
  IImageFormatReader<StjFile>, IImageToRawImage<StjFile>, IImageFromRawImage<StjFile>,
  IImageFormatWriter<StjFile>, IImageInfoReader<StjFile>, IMultiImageFileFormat<StjFile> {

  static string IImageFormatMetadata<StjFile>.PrimaryExtension => ".stj";
  static string[] IImageFormatMetadata<StjFile>.FileExtensions => [".stj"];
  static FormatCapability IImageFormatMetadata<StjFile>.Capabilities => FormatCapability.MultiImage;
  static StjFile IImageFormatReader<StjFile>.FromSpan(ReadOnlySpan<byte> data) => StjReader.FromSpan(data);
  static byte[] IImageFormatWriter<StjFile>.ToBytes(StjFile file) => StjWriter.ToBytes(file);

  /// <summary>A JPEG whose header holds the APP5 <c>3Dpic</c> segment.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => StjReader.HasMarker(header) ? true : null;

  /// <summary>The whole file: a JPEG carrying the APP5 <c>3Dpic</c> segment.</summary>
  public byte[] Jpeg { get; init; } = [];

  /// <summary>Width of the stored side-by-side picture.</summary>
  public int Width { get; init; }

  /// <summary>Height of the stored side-by-side picture.</summary>
  public int Height { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => StjReader.HasMarker(header) && StjReader.FrameSize(header) is { } size
      ? new(size.Width, size.Height, 24, "YCbCr", "Baseline JPEG, side-by-side stereo", 3)
      : null;

  public static int ImageCount(StjFile file) => 3;

  /// <summary>The stored side-by-side picture.</summary>
  public static RawImage ToRawImage(StjFile file) => ToRawImage(file, 0);

  /// <summary>Page 0 is the stored picture, page 1 the left half, page 2 the right half.</summary>
  public static RawImage ToRawImage(StjFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if ((uint)index > 2)
      throw new ArgumentOutOfRangeException(nameof(index), index, "An STJ file has three pages: the pair, the left view and the right view.");

    var composite = PixelConverter.Convert(JpegFile.ToRawImage(JpegReader.FromBytes(file.Jpeg)), PixelFormat.Rgb24);
    return index == 0 ? composite : Half(composite, index == 1);
  }

  /// <summary>Stores a picture that already holds the pair side by side.</summary>
  public static StjFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return StjWriter.Encode(image);
  }

  /// <summary>Stores two views of one size side by side, left first.</summary>
  public static StjFile FromStereoPair(RawImage left, RawImage right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    if (left.Width != right.Width || left.Height != right.Height)
      throw new ArgumentException("Both views of a stereo pair must have the same size.", nameof(right));

    var l = PixelConverter.Convert(left, PixelFormat.Rgb24);
    var r = PixelConverter.Convert(right, PixelFormat.Rgb24);
    var row = l.Width * 3;
    var pixels = new byte[row * 2 * l.Height];
    for (var y = 0; y < l.Height; ++y) {
      l.PixelData.AsSpan(y * row, row).CopyTo(pixels.AsSpan(y * row * 2));
      r.PixelData.AsSpan(y * row, row).CopyTo(pixels.AsSpan(y * row * 2 + row));
    }

    return StjWriter.Encode(new() { Width = l.Width * 2, Height = l.Height, Format = PixelFormat.Rgb24, PixelData = pixels });
  }

  /// <summary>The left or right half of the side-by-side picture; an odd middle column goes to the right view.</summary>
  internal static RawImage Half(RawImage composite, bool left) {
    var half = composite.Width / 2;
    var start = left ? 0 : half;
    var width = left ? half : composite.Width - half;
    if (half == 0)
      throw new InvalidDataException("The STJ picture is too narrow to hold two views.");

    var pixels = new byte[width * composite.Height * 3];
    for (var y = 0; y < composite.Height; ++y)
      composite.PixelData.AsSpan((y * composite.Width + start) * 3, width * 3).CopyTo(pixels.AsSpan(y * width * 3));

    return new() { Width = width, Height = composite.Height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }
}
