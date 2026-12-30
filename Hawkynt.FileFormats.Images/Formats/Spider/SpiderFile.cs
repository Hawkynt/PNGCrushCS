using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Samples;
using FileFormat.Core;

namespace FileFormat.Spider;

/// <summary>One image or volume of a SPIDER file, with the header it came with.</summary>
/// <param name="Header">The image's own header in a stack; <c>null</c> in a simple file and for a new image.</param>
/// <param name="Voxels">The numbers as the file has them: slice after slice, row after row, in the file's byte order.</param>
public sealed record SpiderImage(SpiderHeader? Header, byte[] Voxels);

/// <summary>A SPIDER file: 2-D images, 3-D volumes or their Fourier transforms, alone or in a stack.</summary>
/// <remarks>
/// Laid out after the SPIDER documentation, <c>image_doc.html</c> and <c>fourier.html</c>; see <c>SPEC.md</c>.
/// Every slice of every image is a page, the slices of the first image first. The numbers are measurements, not
/// brightnesses: whole numbers from 0 to 255 or 65535 are shown as they are, anything else spread over sixteen bits
/// between the lowest and highest number of the whole file; a Fourier slice by the magnitude of its coefficients.
/// <see cref="Images"/> always holds the numbers themselves.
/// </remarks>
public sealed class SpiderFile
  : IImageFormatReader<SpiderFile>, IImageToRawImage<SpiderFile>, IImageFromRawImage<SpiderFile>,
    IImageFormatWriter<SpiderFile>, IImageInfoReader<SpiderFile>, IMultiImageFileFormat<SpiderFile> {

  /// <summary>What the text entries a picture of a SPIDER file carries start with.</summary>
  internal const string KeywordPrefix = "SPIDER.";

  private MeasuredSamples.Scale? _scale;

  static string IImageFormatMetadata<SpiderFile>.PrimaryExtension => ".spi";
  static string[] IImageFormatMetadata<SpiderFile>.FileExtensions => [".spi", ".spider"];
  static SpiderFile IImageFormatReader<SpiderFile>.FromSpan(ReadOnlySpan<byte> data) => SpiderReader.FromSpan(data);
  static byte[] IImageFormatWriter<SpiderFile>.ToBytes(SpiderFile file) => SpiderWriter.ToBytes(file);

  /// <summary>Whether these bytes open a SPIDER file: there is no signature, so the header has to add up in one byte order.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => SpiderHeader.Fits(header, false) || SpiderHeader.Fits(header, true) ? true : null;

  /// <summary>Numbers per row (NX); of a Fourier file the record length, twice its coefficients per row.</summary>
  public int Width { get; init; }

  /// <summary>Rows per slice (NY).</summary>
  public int Height { get; init; }

  /// <summary>Slices per image (NZ).</summary>
  public int Depth { get; init; } = 1;

  /// <summary>What the file holds.</summary>
  public SpiderForm Form { get; init; } = SpiderForm.Image;

  /// <summary>How the images are kept.</summary>
  public SpiderLayout Layout { get; init; }

  /// <summary>Whether the numbers are big-endian.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>The header of a simple file, or the overall header of a stack; <c>null</c> for a new file.</summary>
  public SpiderHeader? Header { get; init; }

  /// <summary>The index records of an indexed stack, as the file has them.</summary>
  public byte[] IndexRecords { get; init; } = [];

  /// <summary>The images or volumes: one in a simple file.</summary>
  public IReadOnlyList<SpiderImage> Images { get; init; } = [];

  /// <summary>Whether the numbers are Fourier coefficients, two to a complex number.</summary>
  public bool IsFourier => this.Form < 0;

  /// <summary>How many pixels wide a picture of a slice is: the coefficients per row of a Fourier file.</summary>
  public int PictureWidth => this.IsFourier ? this.Width / 2 : this.Width;

  internal MeasuredSampleType SampleType => this.IsFourier ? MeasuredSampleType.ComplexFloat32 : MeasuredSampleType.Float32;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!SpiderReader.TryReadHeader(header, out var parsed))
      return null;

    var width = parsed.Form < 0 ? parsed.Width / 2 : parsed.Width;
    return new ImageInfo(width, parsed.Height, 16, "Grayscale", "None", checked(parsed.Images * parsed.Depth));
  }

  /// <summary>How many slices there are in all images together.</summary>
  public static int ImageCount(SpiderFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked(file.Images.Count * file.Depth);
  }

  /// <summary>Draws the first slice of the first image.</summary>
  public static RawImage ToRawImage(SpiderFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice, the slices of the first image first.</summary>
  public static RawImage ToRawImage(SpiderFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var image = file.Images[index / file.Depth];
    var sliceBytes = checked(file.Width * file.Height * 4);
    var slice = image.Voxels.AsSpan(index % file.Depth * sliceBytes, sliceBytes);
    file._scale ??= _Measure(file);
    return MeasuredSamples.Picture(slice, file.PictureWidth, file.Height, file.SampleType, file.IsBigEndian, file._scale, KeywordPrefix);
  }

  /// <summary>The range of the whole file, so that slices can be compared.</summary>
  private static MeasuredSamples.Scale _Measure(SpiderFile file)
    => MeasuredSamples.Measure(file.Images.Select(static i => i.Voxels).ToArray(), file.SampleType, file.IsBigEndian);

  /// <summary>Makes a 2-D image from a picture's grey samples, little-endian.</summary>
  /// <remarks>
  /// SPIDER has nothing but floating-point numbers, so every sample becomes the number it stands for; a picture that
  /// came from a SPIDER file gets its numbers back from the range it carries.
  /// </remarks>
  public static SpiderFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (_, voxels) = MeasuredSamples.FromPicture(image, KeywordPrefix, static t => t == MeasuredSampleType.Float32,
      MeasuredSampleType.Float32, MeasuredSampleType.Float32, MeasuredSampleType.Float32, false);
    return new() {
      Width = image.Width,
      Height = image.Height,
      Images = [new(null, voxels)],
    };
  }

  /// <summary>Checks that the model can be written as it stands.</summary>
  internal void Validate() {
    if (this.Width < 1 || this.Height < 1 || this.Depth < 1)
      throw new InvalidDataException($"A SPIDER file needs at least one column, row and slice, not {this.Width} x {this.Height} x {this.Depth}.");
    if (!Enum.IsDefined(this.Form))
      throw new InvalidDataException($"IFORM {(int)this.Form} is not a SPIDER form.");
    if (this.IsFourier && this.Width % 2 != 0)
      throw new InvalidDataException($"A Fourier file has an even record length, not {this.Width}.");
    if (this.Images.Count == 0)
      throw new InvalidDataException("A SPIDER file needs at least one image.");
    if (this.Layout == SpiderLayout.Simple && this.Images.Count != 1)
      throw new InvalidDataException($"A simple SPIDER file holds one image, not {this.Images.Count}; make it a stack.");

    var bytes = checked((long)this.Width * this.Height * this.Depth * 4);
    foreach (var image in this.Images)
      if (image.Voxels.Length != bytes)
        throw new InvalidDataException($"An image of {this.Width} x {this.Height} x {this.Depth} numbers takes {bytes} bytes, not {image.Voxels.Length}.");
  }
}
