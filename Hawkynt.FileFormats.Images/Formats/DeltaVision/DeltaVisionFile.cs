using System;
using System.IO;
using FileFormat.Codecs.Samples;
using FileFormat.Core;

namespace FileFormat.DeltaVision;

/// <summary>A DeltaVision stack: sections of z, wavelength and time in the Priism/IVE variant of MRC.</summary>
/// <remarks>
/// Laid out after the IVE header documentation; see <c>SPEC.md</c>. Every section is a page, in file order; a page is
/// drawn with its first row at the bottom, as Bio-Formats and Priism show it. The samples are measurements: unsigned
/// bytes and words are shown as they are, other numbers as in the other scientific formats here (see
/// <see cref="MeasuredSamples"/>). <see cref="Voxels"/> always holds the samples themselves.
/// </remarks>
public sealed class DeltaVisionFile
  : IImageFormatReader<DeltaVisionFile>, IImageToRawImage<DeltaVisionFile>, IImageFromRawImage<DeltaVisionFile>,
    IImageFormatWriter<DeltaVisionFile>, IImageInfoReader<DeltaVisionFile>, IMultiImageFileFormat<DeltaVisionFile> {

  /// <summary>What the text entries a picture of a DeltaVision file carries start with.</summary>
  internal const string KeywordPrefix = "DV.";

  private MeasuredSamples.Scale? _scale;

  static string IImageFormatMetadata<DeltaVisionFile>.PrimaryExtension => ".dv";
  static string[] IImageFormatMetadata<DeltaVisionFile>.FileExtensions => [".dv", ".r3d", ".r3d_d3d"];
  static DeltaVisionFile IImageFormatReader<DeltaVisionFile>.FromSpan(ReadOnlySpan<byte> data) => DeltaVisionReader.FromSpan(data);
  static byte[] IImageFormatWriter<DeltaVisionFile>.ToBytes(DeltaVisionFile file) => DeltaVisionWriter.ToBytes(file);

  /// <summary>Whether these bytes open a DeltaVision file: <c>dvid</c> -16224 at byte 96 in either byte order, and not MRC2014.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => DeltaVisionHeader.TryOrder(header, out var isBigEndian) && DeltaVisionPixelTypes.IsKnown(DeltaVisionHeader.Int(header, DeltaVisionHeader.PixelType, isBigEndian))
      ? true : null;

  /// <summary>Columns per section.</summary>
  public int Width { get; init; }

  /// <summary>Rows per section.</summary>
  public int Height { get; init; }

  /// <summary>How many sections there are: z × wavelengths × times.</summary>
  public int Sections { get; init; } = 1;

  /// <summary>How the samples are stored.</summary>
  public DeltaVisionPixelType PixelType { get; init; } = DeltaVisionPixelType.UShort;

  /// <summary>How many wavelengths there are.</summary>
  public int Wavelengths { get; init; } = 1;

  /// <summary>How many time points there are.</summary>
  public int Times { get; init; } = 1;

  /// <summary>How the sections follow one another.</summary>
  public DeltaVisionSequence Sequence { get; init; }

  /// <summary>How many z sections there are per wavelength and time.</summary>
  public int ZSections => this.Sections / Math.Max(1, this.Wavelengths * this.Times);

  /// <summary>Whether the file is big-endian.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>The header as read; <c>null</c> for a new file.</summary>
  public DeltaVisionHeader? Header { get; init; }

  /// <summary>How many 4-byte integers the extended header has per section.</summary>
  public int ExtendedIntegers { get; init; }

  /// <summary>How many 4-byte floats the extended header has per section.</summary>
  public int ExtendedFloats { get; init; }

  /// <summary>The extended header as the file has it, possibly longer than the sections need.</summary>
  public byte[] ExtendedHeader { get; init; } = [];

  /// <summary>The samples of every section, in file order and byte order.</summary>
  public byte[] Voxels { get; init; } = [];

  /// <summary>What follows the sections: sub-resolution sets or anything else, as the file has it.</summary>
  public byte[] TrailingData { get; init; } = [];

  internal MeasuredSampleType SampleType => DeltaVisionPixelTypes.SampleType(this.PixelType);

  /// <summary>The section that holds a z, wavelength and time.</summary>
  public int SectionOf(int z, int wavelength, int time) {
    int nz = this.ZSections, nw = Math.Max(1, this.Wavelengths), nt = Math.Max(1, this.Times);
    ArgumentOutOfRangeException.ThrowIfNegative(z);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(z, nz);
    ArgumentOutOfRangeException.ThrowIfNegative(wavelength);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(wavelength, nw);
    ArgumentOutOfRangeException.ThrowIfNegative(time);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(time, nt);
    return this.Sequence switch {
      DeltaVisionSequence.Wzt => wavelength + nw * (z + nz * time),
      DeltaVisionSequence.Zwt => z + nz * (wavelength + nw * time),
      _ => z + nz * (time + nt * wavelength),
    };
  }

  /// <summary>The z, wavelength and time a section holds.</summary>
  public (int Z, int Wavelength, int Time) CoordinatesOf(int section) {
    ArgumentOutOfRangeException.ThrowIfNegative(section);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(section, this.ZSections * Math.Max(1, this.Wavelengths) * Math.Max(1, this.Times));
    int nz = this.ZSections, nw = Math.Max(1, this.Wavelengths), nt = Math.Max(1, this.Times);
    return this.Sequence switch {
      DeltaVisionSequence.Wzt => (section / nw % nz, section % nw, section / (nw * nz)),
      DeltaVisionSequence.Zwt => (section % nz, section / nz % nw, section / (nz * nw)),
      _ => (section % nz, section / (nz * nt), section / nz % nt),
    };
  }

  /// <summary>An integer of the extended header of a section, or <c>null</c> where the extended header has none.</summary>
  public int? ExtendedInteger(int section, int index) {
    var at = this._ExtendedAt(section, index, this.ExtendedIntegers, 0);
    return at < 0 ? null : DeltaVisionHeader.Int(this.ExtendedHeader, at, this.IsBigEndian);
  }

  /// <summary>A float of the extended header of a section, or <c>null</c> where the extended header has none.</summary>
  /// <remarks>DeltaVision puts the photosensor reading, time stamp, stage x, y, z, minimum, maximum, mean, exposure time, ND filter, excitation and emission wavelength, intensity scaling and energy conversion factor here, in that order.</remarks>
  public float? ExtendedFloat(int section, int index) {
    var at = this._ExtendedAt(section, index, this.ExtendedFloats, this.ExtendedIntegers);
    return at < 0 ? null : DeltaVisionHeader.Float(this.ExtendedHeader, at, this.IsBigEndian);
  }

  /// <summary>Where a number of a section's extended header is, or -1 where there is none.</summary>
  private int _ExtendedAt(int section, int index, int count, int before) {
    if (index < 0 || index >= count || section < 0)
      return -1;

    var at = ((long)section * (this.ExtendedIntegers + this.ExtendedFloats) + before + index) * 4;
    return at + 4 > this.ExtendedHeader.Length ? -1 : (int)at;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!DeltaVisionHeader.TryOrder(header, out var isBigEndian))
      return null;

    var type = DeltaVisionHeader.Int(header, DeltaVisionHeader.PixelType, isBigEndian);
    if (!DeltaVisionPixelTypes.IsKnown(type))
      return null;

    return new ImageInfo(
      DeltaVisionHeader.Int(header, DeltaVisionHeader.NumCol, isBigEndian), DeltaVisionHeader.Int(header, DeltaVisionHeader.NumRow, isBigEndian),
      type == (int)DeltaVisionPixelType.Byte ? 8 : 16, "Grayscale", "None", DeltaVisionHeader.Int(header, DeltaVisionHeader.NumSections, isBigEndian));
  }

  /// <summary>How many sections there are.</summary>
  public static int ImageCount(DeltaVisionFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Sections;
  }

  /// <summary>Draws the first section.</summary>
  public static RawImage ToRawImage(DeltaVisionFile file) => ToRawImage(file, 0);

  /// <summary>Draws a section, its first row at the bottom.</summary>
  public static RawImage ToRawImage(DeltaVisionFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Sections);

    var size = MeasuredSamples.SizeOf(file.SampleType);
    var row = checked(file.Width * size);
    var sectionBytes = checked(row * file.Height);
    var section = file.Voxels.AsSpan(checked(index * sectionBytes), sectionBytes);
    var flipped = new byte[sectionBytes];
    for (var y = 0; y < file.Height; ++y)
      section.Slice(y * row, row).CopyTo(flipped.AsSpan((file.Height - 1 - y) * row));

    file._scale ??= MeasuredSamples.Measure(file.Voxels, file.SampleType, file.IsBigEndian);
    return MeasuredSamples.Picture(flipped, file.Width, file.Height, file.SampleType, file.IsBigEndian, file._scale, KeywordPrefix);
  }

  /// <summary>Makes a single section from a picture's grey samples, little-endian, its bottom row first.</summary>
  /// <remarks>8-bit pictures become bytes, deeper ones unsigned words, floating-point ones floats; a picture that came from a DeltaVision file gets its type and numbers back.</remarks>
  public static DeltaVisionFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (type, samples) = MeasuredSamples.FromPicture(image, KeywordPrefix, static t => DeltaVisionPixelTypes.Of(t) != null,
      MeasuredSampleType.Byte, MeasuredSampleType.UInt16, MeasuredSampleType.Float32, false);

    var row = image.Width * MeasuredSamples.SizeOf(type);
    var voxels = new byte[samples.Length];
    for (var y = 0; y < image.Height; ++y)
      samples.AsSpan(y * row, row).CopyTo(voxels.AsSpan((image.Height - 1 - y) * row));

    return new() { Width = image.Width, Height = image.Height, PixelType = DeltaVisionPixelTypes.Of(type)!.Value, Voxels = voxels };
  }

  /// <summary>Checks that the model can be written as it stands.</summary>
  internal void Validate() {
    if (this.Width < 1 || this.Height < 1 || this.Sections < 1)
      throw new InvalidDataException($"A DeltaVision file needs at least one column, row and section, not {this.Width} x {this.Height} x {this.Sections}.");
    if (!Enum.IsDefined(this.PixelType))
      throw new InvalidDataException($"Pixel type {(int)this.PixelType} is not one this package writes.");
    if (!Enum.IsDefined(this.Sequence))
      throw new InvalidDataException($"Image sequence {(int)this.Sequence} is not ZTW, WZT or ZWT.");
    if (this.Wavelengths is < 1 or > short.MaxValue || this.Times is < 1 or > short.MaxValue || this.Sections % (this.Wavelengths * this.Times) != 0)
      throw new InvalidDataException($"{this.Sections} sections cannot be {this.Wavelengths} wavelengths x {this.Times} times x z.");
    if (this.ExtendedIntegers is < 0 or > short.MaxValue || this.ExtendedFloats is < 0 or > short.MaxValue)
      throw new InvalidDataException("The extended header counts must fit 16 bits.");

    var bytes = checked((long)this.Width * this.Height * this.Sections * MeasuredSamples.SizeOf(this.SampleType));
    if (this.Voxels.Length != bytes)
      throw new InvalidDataException($"{this.Sections} sections of {this.Width} x {this.Height} {this.PixelType} take {bytes} bytes, not {this.Voxels.Length}.");
  }
}
