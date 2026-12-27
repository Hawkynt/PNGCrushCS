using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.MrTrix;

/// <summary>An MRtrix3 image: <c>.mif</c> (header and voxels in one file), <c>.mif.gz</c>, or <c>.mih</c> with the voxels beside it.</summary>
/// <remarks>
/// Written from MRtrix3's own description of its formats ("MRtrix image formats" in its documentation). A text
/// header of <c>key: value</c> lines between <c>mrtrix image</c> and <c>END</c> says how large the image is, how its
/// voxels lie in the file and what they are; anything after <c>#</c> is a comment. The names of the data types,
/// the most-significant-first order of bits and where <c>mrconvert</c> puts the voxels were checked against
/// MRtrix3 3.0.8, which read every fixture and every file written here.
/// <para/>
/// Every plane of the first two axes is an image of its own, for every position along the others: the third axis
/// fastest. See <see cref="VolumeSamples"/> for how numbers become grey; <see cref="Data"/> holds the numbers as
/// the file has them, and <see cref="this[int[]]"/> finds one by its position.
/// </remarks>
[FormatMagicBytes([0x6D, 0x72, 0x74, 0x72, 0x69, 0x78, 0x20, 0x69, 0x6D, 0x61, 0x67, 0x65])]
[VerifiedBy(ConformanceOracle.MrTrix)]
public sealed class MrTrixFile
  : IImageFormatReader<MrTrixFile>, IImageToRawImage<MrTrixFile>, IImageFromRawImage<MrTrixFile>,
    IImageFormatWriter<MrTrixFile>, IImageInfoReader<MrTrixFile>, IMultiImageFileFormat<MrTrixFile> {

  /// <summary>What the text entries carrying type and range start with.</summary>
  private const string _PREFIX = "MRtrix.";

  private VolumeSamples.Range? _range;
  private (long[] Strides, long Start)? _strides;

  static string IImageFormatMetadata<MrTrixFile>.PrimaryExtension => ".mif";
  static string[] IImageFormatMetadata<MrTrixFile>.FileExtensions => [".mif", ".mih", ".mif.gz"];
  static MrTrixFile IImageFormatReader<MrTrixFile>.FromSpan(ReadOnlySpan<byte> data) => MrTrixReader.FromSpan(data);
  static MrTrixFile IImageFormatReader<MrTrixFile>.FromFile(FileInfo file) => MrTrixReader.FromFile(file);
  static byte[] IImageFormatWriter<MrTrixFile>.ToBytes(MrTrixFile file) => MrTrixWriter.ToBytes(file);
  static void IImageFormatWriter<MrTrixFile>.WriteCompanions(MrTrixFile file, FileInfo target) => MrTrixWriter.WriteCompanions(file, target);

  /// <summary>Whether these bytes open an MRtrix image, under gzip too.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => MrTrixHeader.StartsWithMagic(VolumeGzip.Peek(header, MrTrixHeader.Magic.Length + 1)) ? true : null;

  /// <summary>The size along every axis.</summary>
  public int[] Dimensions { get; init; } = [1, 1];

  /// <summary>The voxel size along every axis, in millimetres (or seconds, or whatever the axis is).</summary>
  public double[] VoxelSizes { get; init; } = [1, 1];

  /// <summary>The voxel sizes as MRtrix reports them: along the first three axes times the length of the transform's column, which MRtrix folds into the size when it is not 1.</summary>
  public double[] SpatialVoxelSizes => this.VoxelSizes.Select((size, axis) => axis < 3 && this.Transform is { } t
    ? size * Math.Sqrt(t[0, axis] * t[0, axis] + t[1, axis] * t[1, axis] + t[2, axis] * t[2, axis])
    : size).ToArray();

  /// <summary>How the voxels lie in the file, as MRtrix counts strides: ±(rank + 1), the smallest rank stepping fastest, a minus running backwards.</summary>
  public int[] Layout { get; init; } = [1, 2];

  /// <summary>What the voxels are stored as.</summary>
  public MrTrixDataType DataType { get; init; } = new(VolumeSampleType.UInt8, false);

  /// <summary>The first three rows of the voxel-to-scanner transform, or <c>null</c> where the header has none.</summary>
  public double[,]? Transform { get; init; }

  /// <summary>The offset and the scale every stored number is read with, or <c>null</c> for none.</summary>
  public (double Offset, double Scale)? Scaling { get; init; }

  /// <summary>Every other line of the header, in order: <c>dw_scheme</c>, <c>comments</c>, <c>command_history</c> and whatever else.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Properties { get; init; } = [];

  /// <summary>The voxels as the file has them, in the order <see cref="Layout"/> gives.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>For a <c>.mih</c>: the name of the file the voxels are in, beside the header; <c>null</c> for a <c>.mif</c>.</summary>
  public string? DataFileName { get; init; }

  /// <summary>Whether the image is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The diffusion gradient table, a row of four numbers (direction and b-value) for every volume; empty without one.</summary>
  public IReadOnlyList<double[]> DiffusionScheme => this.Properties
    .Where(static p => p.Key.Equals("dw_scheme", StringComparison.Ordinal))
    .Select(static p => p.Value.Split(',').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray())
    .ToList();

  /// <summary>The comments, one a line.</summary>
  public IEnumerable<string> Comments => this.Properties.Where(static p => p.Key.Equals("comments", StringComparison.Ordinal)).Select(static p => p.Value);

  /// <summary>How many voxels there are in all.</summary>
  public long VoxelCount => this.Dimensions.Aggregate(1L, static (a, b) => a * b);

  /// <summary>The stored number at a position, one index an axis.</summary>
  public double this[params int[] position] => VolumeSamples.Read(this.Data, this._Index(position), this.DataType.Type, this.DataType.IsBigEndian, true);

  /// <summary>The real and the imaginary part of the stored number at a position; of a real number the number and 0.</summary>
  public (double Real, double Imaginary) ComplexAt(params int[] position) => VolumeSamples.ReadComplex(this.Data, this._Index(position), this.DataType.Type, this.DataType.IsBigEndian);

  /// <summary>The number at a position after the header's scaling.</summary>
  public double ValueAt(params int[] position) => this.Scaling is var (offset, scale) ? offset + scale * this[position] : this[position];

  private long _Index(ReadOnlySpan<int> position) {
    var (strides, start) = this._strides ??= MrTrixHeader.StridesOf(this.Dimensions, this.Layout);
    var index = start;
    for (var axis = 0; axis < strides.Length; ++axis) {
      var at = axis < position.Length ? position[axis] : 0;
      ArgumentOutOfRangeException.ThrowIfNegative(at);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(at, this.Dimensions[axis]);
      index += at * strides[axis];
    }

    return index;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var start = VolumeGzip.Peek(header, Math.Min(MrTrixHeader.LargestLength, 1 << 16));
    if (MrTrixHeader.TryParse(start, out var parsed) != null)
      return null;

    var count = parsed!.Dimensions.Skip(2).Aggregate(1L, static (a, b) => a * b);
    return new(parsed.Dimensions[0], parsed.Dimensions.Length > 1 ? parsed.Dimensions[1] : 1, parsed.DataType.Type == VolumeSampleType.UInt8 && parsed.Scaling == null ? 8 : 16,
      "Grayscale", VolumeGzip.IsGzip(header) ? "GZip" : "None", (int)Math.Min(count, int.MaxValue));
  }

  /// <summary>How many planes of the first two axes there are.</summary>
  public static int ImageCount(MrTrixFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked((int)file.Dimensions.Skip(2).Aggregate(1L, static (a, b) => a * b));
  }

  /// <summary>Draws the first plane.</summary>
  public static RawImage ToRawImage(MrTrixFile file) => ToRawImage(file, 0);

  /// <summary>Draws a plane of the first two axes, the third axis counting fastest.</summary>
  public static RawImage ToRawImage(MrTrixFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var width = file.Dimensions[0];
    var height = file.Dimensions.Length > 1 ? file.Dimensions[1] : 1;
    var position = new int[file.Dimensions.Length];
    var rest = index;
    for (var axis = 2; axis < position.Length; ++axis) {
      position[axis] = rest % file.Dimensions[axis];
      rest /= file.Dimensions[axis];
    }

    var type = file.DataType.Type;
    var range = file._range ??= VolumeSamples.Range.Of(type, _AllValues(file), file.Scaling is { } s && s != (0, 1));
    var values = new double[checked(width * height)];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        position[0] = x;
        if (position.Length > 1)
          position[1] = y;
        values[y * width + x] = file.ValueAt(position);
      }

    return VolumeSamples.Render(width, height, i => values[i], range, _PREFIX, file.DataType.ToString());
  }

  private static IEnumerable<double> _AllValues(MrTrixFile file) {
    var (offset, scale) = file.Scaling ?? (0, 1);
    for (long i = 0; i < file.VoxelCount; ++i)
      yield return offset + scale * VolumeSamples.Read(file.Data, i, file.DataType.Type, file.DataType.IsBigEndian, true);
  }

  /// <summary>Makes a two-dimensional image from a picture's grey samples.</summary>
  /// <remarks>
  /// Eight bits become <c>UInt8</c>, more <c>UInt16LE</c>, floating-point samples <c>Float32LE</c>. A picture that
  /// came from an MRtrix image gets its type and, where they were spread, its numbers back.
  /// </remarks>
  public static MrTrixFile FromRawImage(RawImage image) => _FromRawImage(image, false, null);

  static MrTrixFile IImageFromRawImage<MrTrixFile>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".gz", StringComparison.OrdinalIgnoreCase), extension.EndsWith(".mih", StringComparison.OrdinalIgnoreCase) ? "image.dat" : null);

  static MrTrixFile IImageFromRawImage<MrTrixFile>.FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, target.Name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase),
      target.Extension.Equals(".mih", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(target.Name, ".dat") : null);
  }

  private static MrTrixFile _FromRawImage(RawImage image, bool isCompressed, string? dataFileName) {
    var (sampleType, values) = VolumeSamples.Gather(image, _PREFIX, static text => MrTrixDataType.Parse(text)?.Type);
    var type = new MrTrixDataType(sampleType, false);
    var data = new byte[VolumeSamples.BytesFor(sampleType, values.Length)];
    for (var i = 0; i < values.Length; ++i)
      VolumeSamples.Write(data, i, sampleType, false, values[i], true);

    return new() {
      Dimensions = [image.Width, image.Height],
      VoxelSizes = [1, 1],
      Layout = [1, 2],
      DataType = type,
      Transform = new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } },
      Data = data,
      IsCompressed = isCompressed,
      DataFileName = dataFileName,
    };
  }
}
