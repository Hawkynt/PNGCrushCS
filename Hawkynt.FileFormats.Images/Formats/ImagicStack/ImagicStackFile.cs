using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Samples;
using FileFormat.Core;

namespace FileFormat.ImagicStack;

/// <summary>An IMAGIC image stack or volume of Image Science's IMAGIC, EMAN2 and others: a .hed header file and a .img density file.</summary>
/// <remarks>
/// Laid out after Image Science's "IMAGIC Formats and Conventions" (IMAGIC-4D header, with the old IMAGIC-5 page); see
/// <c>SPEC.md</c>. Every section is a page: the images of a stack, or the planes of the volumes one after the other. The
/// numbers are densities, not brightnesses: whole numbers from 0 to 255 or 65535 are shown as they are, anything else
/// spread over sixteen bits between the lowest and highest density of the whole file; a complex density by its magnitude.
/// <see cref="Voxels"/> always holds the numbers themselves.
/// </remarks>
[FormatDetectionPriority(90)]
public sealed class ImagicStackFile
  : IImageFormatReader<ImagicStackFile>, IImageToRawImage<ImagicStackFile>, IImageFromRawImage<ImagicStackFile>,
    IImageFormatWriter<ImagicStackFile>, IImageInfoReader<ImagicStackFile>, IMultiImageFileFormat<ImagicStackFile> {

  /// <summary>What the text entries a picture of an IMAGIC file carries start with.</summary>
  internal const string KeywordPrefix = "IMAGIC.";

  private MeasuredSamples.Scale? _scale;

  static string IImageFormatMetadata<ImagicStackFile>.PrimaryExtension => ".hed";
  static string[] IImageFormatMetadata<ImagicStackFile>.FileExtensions => [".hed", ".img"];
  static ImagicStackFile IImageFormatReader<ImagicStackFile>.FromSpan(ReadOnlySpan<byte> data) => ImagicStackReader.FromSpan(data);
  static ImagicStackFile IImageFormatReader<ImagicStackFile>.FromFile(FileInfo file) => ImagicStackReader.FromFile(file);
  static byte[] IImageFormatWriter<ImagicStackFile>.ToBytes(ImagicStackFile file) => ImagicStackWriter.ToBytes(file);
  static void IImageFormatWriter<ImagicStackFile>.WriteCompanions(ImagicStackFile file, FileInfo target) => ImagicStackWriter.WriteCompanions(file, target);

  /// <summary>Whether these bytes open an IMAGIC header file: the first record has to add up in one byte order.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => ImagicStackReader.TryReadFirst(header, out _) ? true : null;

  /// <summary>Pixels per line, IYLP.</summary>
  public int Width { get; init; }

  /// <summary>Lines per section, IXLP.</summary>
  public int Height { get; init; }

  /// <summary>How many sections there are, IFOL + 1.</summary>
  public int Sections { get; init; } = 1;

  /// <summary>Sections per volume, IZLP: 1 for a stack of images.</summary>
  public int Depth { get; init; } = 1;

  /// <summary>How the densities are stored.</summary>
  public ImagicStackDataType DataType { get; init; } = ImagicStackDataType.Real;

  /// <summary>Whether the words of both files are big-endian.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>Blocks of 256 words per header record, NBLOCKS.</summary>
  public int HeaderBlocks { get; init; } = 1;

  /// <summary>The header record of every section as the file has them; empty for a new file.</summary>
  public IReadOnlyList<ImagicStackHeader> Headers { get; init; } = [];

  /// <summary>The densities, line by line, section by section, in the file's byte order.</summary>
  public byte[] Voxels { get; init; } = [];

  /// <summary>Bytes of the .img file after the last section.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>Whether a write by path names the .img half as the main file.</summary>
  public bool MainFileIsImage { get; init; }

  /// <summary>How many volumes, or images of a stack, there are: I4LP.</summary>
  public int Objects => this.Depth > 0 ? this.Sections / this.Depth : 0;

  internal MeasuredSampleType SampleType => ImagicStackDataTypes.SampleType(this.DataType);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!ImagicStackReader.TryReadFirst(header, out var first))
      return null;

    return new ImageInfo(first.Width, first.Height, first.Type == ImagicStackDataType.Pack ? 8 : 16, "Grayscale", "None", first.Sections);
  }

  /// <summary>How many sections there are.</summary>
  public static int ImageCount(ImagicStackFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Sections;
  }

  /// <summary>Draws the first section.</summary>
  public static RawImage ToRawImage(ImagicStackFile file) => ToRawImage(file, 0);

  /// <summary>Draws a section.</summary>
  public static RawImage ToRawImage(ImagicStackFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Sections);

    var sectionBytes = checked(file.Width * file.Height * ImagicStackDataTypes.SizeOf(file.DataType));
    file._scale ??= MeasuredSamples.Measure(file.Voxels, file.SampleType, file.IsBigEndian);
    return MeasuredSamples.Picture(file.Voxels.AsSpan(checked(index * sectionBytes), sectionBytes), file.Width, file.Height,
      file.SampleType, file.IsBigEndian, file._scale, KeywordPrefix);
  }

  /// <summary>Makes a one-image stack from a picture's grey samples, little-endian.</summary>
  /// <remarks>
  /// 8-bit pictures become PACK, deeper and floating-point ones REAL, which holds every 16-bit sample exactly; a picture
  /// that came from an IMAGIC file gets its numbers and type back from what it carries.
  /// </remarks>
  public static ImagicStackFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (type, voxels) = MeasuredSamples.FromPicture(image, KeywordPrefix, static t => ImagicStackDataTypes.Of(t) != null,
      MeasuredSampleType.Byte, MeasuredSampleType.Float32, MeasuredSampleType.Float32, false);
    return new() {
      Width = image.Width,
      Height = image.Height,
      DataType = ImagicStackDataTypes.Of(type)!.Value,
      Voxels = voxels,
    };
  }

  /// <summary>As <see cref="FromRawImage(RawImage)"/>, remembering which half of the pair the path names.</summary>
  public static ImagicStackFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    var file = FromRawImage(image);
    return new() {
      Width = file.Width, Height = file.Height, DataType = file.DataType, Voxels = file.Voxels,
      MainFileIsImage = ImagicStackReader.IsImageHalf(target),
    };
  }

  /// <summary>Checks that the model can be written as it stands.</summary>
  internal void Validate() {
    if (this.Width < 1 || this.Height < 1 || this.Sections < 1 || this.Depth < 1)
      throw new InvalidDataException($"An IMAGIC file needs at least one pixel, line, section and plane, not {this.Width} x {this.Height} x {this.Sections} / {this.Depth}.");
    if (!Enum.IsDefined(this.DataType))
      throw new InvalidDataException($"{this.DataType} is not an IMAGIC type.");
    if (this.Sections % this.Depth != 0)
      throw new InvalidDataException($"{this.Sections} sections are not whole volumes of {this.Depth}.");
    if (this.HeaderBlocks is < 1 or > ImagicStackReader.MostHeaderBlocks)
      throw new InvalidDataException($"NBLOCKS {this.HeaderBlocks} is not between 1 and {ImagicStackReader.MostHeaderBlocks}.");

    var bytes = (long)this.Width * this.Height * this.Sections * ImagicStackDataTypes.SizeOf(this.DataType);
    if (this.Voxels.Length != bytes)
      throw new InvalidDataException($"{this.Sections} sections of {this.Width} x {this.Height} {this.DataType} take {bytes} bytes, not {this.Voxels.Length}.");
    if ((long)this.Width * this.Height * ImagicStackDataTypes.SizeOf(this.DataType) > int.MaxValue)
      throw new InvalidDataException("A section takes more bytes than RSIZE can say.");

    if (this.Headers.Count == 0)
      return;
    if (this.Headers.Count != this.Sections)
      throw new InvalidDataException($"There are {this.Headers.Count} header records for {this.Sections} sections.");
    foreach (var header in this.Headers)
      if (header.Bytes.Length != this.HeaderBlocks * ImagicStackHeader.BlockSize || header.IsBigEndian != this.IsBigEndian)
        throw new InvalidDataException($"Every header record has {this.HeaderBlocks} blocks in the file's byte order.");
  }
}
