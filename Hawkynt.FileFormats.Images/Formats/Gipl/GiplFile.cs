using System;
using System.Linq;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.Gipl;

/// <summary>A GIPL volume (Guy's Image Processing Lab, <c>.gipl</c>, or <c>.gipl.gz</c> under gzip).</summary>
/// <remarks>
/// Converted from ITK's <c>itkGiplImageIO.cxx</c> (Apache-2.0); the type codes and both magic numbers are ITK's and
/// IRTK's. A header of 256 big-endian bytes is followed by the voxels, big-endian, x fastest, then y, z and t.
/// <para/>
/// Every slice of every frame is an image of its own, the slices of the first frame first. See
/// <see cref="VolumeSamples"/> for how numbers become grey; <see cref="Voxels"/> always holds the numbers themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.SimpleItk)]
public sealed class GiplFile
  : IImageFormatReader<GiplFile>, IImageToRawImage<GiplFile>, IImageFromRawImage<GiplFile>,
    IImageFormatWriter<GiplFile>, IImageInfoReader<GiplFile>, IMultiImageFileFormat<GiplFile> {

  /// <summary>What the text entries carrying type and range start with.</summary>
  private const string _PREFIX = "GIPL.";

  private VolumeSamples.Range? _range;

  static string IImageFormatMetadata<GiplFile>.PrimaryExtension => ".gipl";
  static string[] IImageFormatMetadata<GiplFile>.FileExtensions => [".gipl", ".gipl.gz"];
  static GiplFile IImageFormatReader<GiplFile>.FromSpan(ReadOnlySpan<byte> data) => GiplReader.FromSpan(data);
  static byte[] IImageFormatWriter<GiplFile>.ToBytes(GiplFile file) => GiplWriter.ToBytes(file);

  /// <summary>Whether these bytes open a GIPL volume, looking under gzip where there is one: one of the magic numbers at 252 and a known type.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var start = VolumeGzip.Peek(header, GiplHeader.Size);
    if (start.Length < GiplHeader.Size)
      return null;

    return GiplHeader.TryParse(start, out _) == null ? true : null;
  }

  /// <summary>Voxels in a row (x).</summary>
  public int Width { get; init; }

  /// <summary>Rows in a slice (y).</summary>
  public int Height { get; init; }

  /// <summary>Slices in a frame (z).</summary>
  public int Depth { get; init; } = 1;

  /// <summary>Frames (t).</summary>
  public int Frames { get; init; } = 1;

  /// <summary>What the voxels are stored as.</summary>
  public GiplImageType ImageType { get; init; } = GiplImageType.UChar;

  /// <summary>The voxels as the file has them: big-endian, x fastest, then y, z and t.</summary>
  public byte[] Voxels { get; init; } = [];

  /// <summary>The size of a voxel along x, y, z and t, in millimetres.</summary>
  public float[] Spacing { get; init; } = [1, 1, 1, 1];

  /// <summary>Where the first voxel lies along x, y, z and t.</summary>
  public double[] Origin { get; init; } = [0, 0, 0, 0];

  /// <summary>The patient or text field of 80 bytes, as the file has it.</summary>
  public byte[] PatientText { get; init; } = [];

  /// <summary>The twenty numbers of the matrix field.</summary>
  public float[] Matrix { get; init; } = new float[20];

  /// <summary>The orientation flag: 9 axial, 10 coronal, 11 sagittal and so on.</summary>
  public byte Orientation { get; init; }

  /// <summary>The second flag, which nothing is known to use.</summary>
  public byte Flag2 { get; init; }

  /// <summary>The lowest voxel value the header states.</summary>
  public double Minimum { get; init; }

  /// <summary>The highest voxel value the header states.</summary>
  public double Maximum { get; init; }

  /// <summary>What is added to a voxel to calibrate it.</summary>
  public float PixelValueOffset { get; init; }

  /// <summary>What a voxel is multiplied by to calibrate it.</summary>
  public float PixelValueCalibration { get; init; }

  /// <summary>The gap between slices.</summary>
  public float InterSliceGap { get; init; }

  /// <summary>The user-defined field.</summary>
  public float UserDefined { get; init; }

  /// <summary>Which of the two magic numbers the file has; <see cref="GiplHeader.Magic"/> unless it has the other one.</summary>
  public uint Magic { get; init; } = GiplHeader.Magic;

  /// <summary>What follows the voxels, normally nothing.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>Whether the volume is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The stored type as one of the types volumes share; a mask's is bytes.</summary>
  public VolumeSampleType SampleType => GiplHeader.SampleTypeOf(this.ImageType);

  /// <summary>The number at a voxel.</summary>
  public double this[int x, int y, int z = 0, int t = 0]
    => VolumeSamples.Read(this.Voxels, (((long)t * this.Depth + z) * this.Height + y) * this.Width + x, this.SampleType, true);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (GiplHeader.TryParse(VolumeGzip.Peek(header, GiplHeader.Size), out var parsed) != null)
      return null;

    return new(parsed.Width, parsed.Height, parsed.ImageType is GiplImageType.UChar ? 8 : 16, "Grayscale",
      VolumeGzip.IsGzip(header) ? "GZip" : "None", checked(parsed.Depth * parsed.Frames));
  }

  /// <summary>How many slices there are in all frames together.</summary>
  public static int ImageCount(GiplFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked(file.Depth * file.Frames);
  }

  /// <summary>Draws the first slice.</summary>
  public static RawImage ToRawImage(GiplFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice, the slices of the first frame first.</summary>
  public static RawImage ToRawImage(GiplFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var type = file.SampleType;
    var count = (long)file.Width * file.Height;
    var range = file._range ??= VolumeSamples.Range.Of(file.ImageType == GiplImageType.Binary ? VolumeSampleType.Bit : type, Enumerable.Range(0, (int)(count * ImageCount(file))).Select(i => VolumeSamples.Read(file.Voxels, i, type, true)));
    var first = index * count;
    return VolumeSamples.Render(file.Width, file.Height, i => VolumeSamples.Read(file.Voxels, first + i, type, true), range, _PREFIX, file.ImageType.ToString());
  }

  /// <summary>Makes a volume of a single slice from a picture's grey samples.</summary>
  /// <remarks>
  /// Eight bits become unsigned bytes, more unsigned words, floating-point samples single precision. A picture that
  /// came from a GIPL volume gets its type and, where they were spread, its numbers back.
  /// </remarks>
  public static GiplFile FromRawImage(RawImage image) => _FromRawImage(image, false);

  static GiplFile IImageFromRawImage<GiplFile>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));

  private static GiplFile _FromRawImage(RawImage image, bool isCompressed) {
    var (sampleType, values) = VolumeSamples.Gather(image, _PREFIX, static text => Enum.TryParse<GiplImageType>(text, out var t) && Enum.IsDefined(t) ? t == GiplImageType.Binary ? VolumeSampleType.Bit : GiplHeader.SampleTypeOf(t) : null);
    var type = GiplHeader.ImageTypeOf(sampleType);
    var stored = GiplHeader.SampleTypeOf(type);
    var voxels = new byte[VolumeSamples.BytesFor(stored, values.Length)];
    for (var i = 0; i < values.Length; ++i)
      VolumeSamples.Write(voxels, i, stored, true, values[i]);

    return new() { Width = image.Width, Height = image.Height, ImageType = type, Voxels = voxels, IsCompressed = isCompressed };
  }
}
