using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.FreeSurferMgh;

/// <summary>A FreeSurfer volume (.mgh, or .mgz under gzip): scans of a head, labels of its parts, or values over a surface.</summary>
/// <remarks>
/// Converted from nibabel's <c>freesurfer/mghformat.py</c> (MIT). What nibabel leaves out — the tags behind the
/// scan parameters, tensors, complex numbers and what the upper bytes of the version say — follows FreeSurfer's own
/// description and behaviour.
/// <para/>
/// A header of 284 bytes, most of them unused, is followed by the voxels: big-endian, a row after the other, a slice
/// after the other and a frame after the other. Behind them come five scan parameters and then tags, all optional.
/// <para/>
/// Every slice of every frame is an image of its own, the slices of the first frame first. The voxels are
/// measurements, not brightnesses, so a picture is one way of looking at them. Unsigned bytes and unsigned words are
/// shown as they are, and so are other whole numbers where all of the volume lies between 0 and 65535. Anything else
/// is spread over sixteen bits between the lowest and the highest number of the whole volume, so that slices can be
/// compared; complex numbers by their magnitude. <see cref="Voxels"/> always holds the numbers themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Nibabel)]
public sealed class FreeSurferMghFile
  : IImageFormatReader<FreeSurferMghFile>, IImageToRawImage<FreeSurferMghFile>, IImageFromRawImage<FreeSurferMghFile>,
    IImageFormatWriter<FreeSurferMghFile>, IImageInfoReader<FreeSurferMghFile>, IMultiImageFileFormat<FreeSurferMghFile> {

  /// <summary>What the voxels' type and range are called when a picture carries them as text.</summary>
  private const string _KEYWORD_PREFIX = "MGH.";

  private const string _DATA_TYPE = _KEYWORD_PREFIX + "DataType";
  private const string _LOWEST = _KEYWORD_PREFIX + "Lowest";
  private const string _HIGHEST = _KEYWORD_PREFIX + "Highest";

  /// <summary>The highest number that is known to say what a volume is for: 0 a scan, 1 labels, 2 a shape, 3 and 4 warps.</summary>
  private const int _LAST_KNOWN_INTENT = 4;

  private _Scale? _scale;

  static string IImageFormatMetadata<FreeSurferMghFile>.PrimaryExtension => ".mgh";
  static string[] IImageFormatMetadata<FreeSurferMghFile>.FileExtensions => [".mgh", ".mgz", ".mgh.gz"];
  static FreeSurferMghFile IImageFormatReader<FreeSurferMghFile>.FromSpan(ReadOnlySpan<byte> data) => FreeSurferMghReader.FromSpan(data);
  static byte[] IImageFormatWriter<FreeSurferMghFile>.ToBytes(FreeSurferMghFile file) => FreeSurferMghWriter.ToBytes(file);

  /// <summary>Whether these bytes open a volume, looking under gzip where there is one.</summary>
  /// <remarks>
  /// A one in four bytes is not much of a signature, so the size, the type and the flag have to make sense too. A
  /// header cut off before gzip yields enough leaves the question open.
  /// </remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var start = FreeSurferMghReader.Peek(header);
    if (start.Length < FreeSurferMghHeader.EssentialSize)
      return null;

    return FreeSurferMghHeader.TryParse(start, out var parsed) == null && parsed is { Intent: <= _LAST_KNOWN_INTENT, RasFlag: >= -1 and <= 1 } ? true : null;
  }

  /// <summary>How many voxels a row has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows a slice has.</summary>
  public int Height { get; init; }

  /// <summary>How many slices a frame has.</summary>
  public int Depth { get; init; } = 1;

  /// <summary>How many frames there are: moments, directions, or whatever else was measured at each voxel.</summary>
  public int Frames {
    get => FreeSurferMghHeader.FramesOf(this.DataType, this.StatedFrames);
    init => this.StatedFrames = value;
  }

  /// <summary>How many frames the header states, which a tensor's nine need not be.</summary>
  internal int StatedFrames { get; init; } = 1;

  /// <summary>What the voxels are stored as.</summary>
  public FreeSurferMghDataType DataType { get; init; }

  /// <summary>The voxels as the file has them: big-endian, by column, then row, then slice, then frame.</summary>
  public byte[] Voxels { get; init; } = [];

  /// <summary>What the volume is for: 0 a scan, 1 labels, 2 a shape, 3 a warp and 4 its inverse.</summary>
  public int Intent { get; init; }

  /// <summary>The degrees of freedom of a statistic, or how many scans were averaged.</summary>
  public int DegreesOfFreedom { get; init; }

  /// <summary>The flag that says whether there is a geometry, as the file has it: there is one above 0.</summary>
  internal short RasFlag { get; init; }

  /// <summary>Where the voxels lie, or <c>null</c> where the file does not say; see <see cref="VoxelToRas"/>.</summary>
  public FreeSurferMghGeometry? Geometry { get; init; }

  /// <summary>What the header holds from the geometry on, for what this reader has no name for.</summary>
  internal byte[] Unused { get; init; } = [];

  /// <summary>How the volume was scanned, or <c>null</c> where the file ends with the voxels.</summary>
  public FreeSurferMghScanParameters? ScanParameters { get; init; }

  /// <summary>The tags in the order of the file.</summary>
  public IReadOnlyList<FreeSurferMghTag> Tags { get; init; } = [];

  /// <summary>What follows the last tag that could be told apart; normally empty, except in warps.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>Whether the volume is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The commands the volume went through, first to last.</summary>
  public IEnumerable<string> CommandLines => this.Tags.Where(static t => t.Id == FreeSurferMghTagId.CommandLine).Select(static t => t.Text);

  /// <summary>The path of the Talairach transform, or <c>null</c> without one.</summary>
  public string? TransformPath => this.Tags.Where(static t => t.Id is FreeSurferMghTagId.Transform or FreeSurferMghTagId.OldTransform).Select(static t => t.Text).LastOrDefault();

  /// <summary>The phase-encoding direction, or <c>null</c> where the file does not state one.</summary>
  public string? PhaseEncodingDirection => this.Tags.Where(static t => t.Id == FreeSurferMghTagId.PhaseEncodingDirection).Select(static t => t.Text).LastOrDefault();

  /// <summary>The strength of the scanner's field in tesla, or <c>null</c> where the file does not state it.</summary>
  /// <remarks>The one number that is not big-endian: FreeSurfer writes it as the machine has it, which is little-endian.</remarks>
  public float? FieldStrength => this.Tags.Where(static t => t.Id == FreeSurferMghTagId.FieldStrength && t.Data.Length == sizeof(float))
    .Select(static t => (float?)BinaryPrimitives.ReadSingleLittleEndian(t.Data)).LastOrDefault();

  /// <summary>The names and colours of the labels, or <c>null</c> without a colour table.</summary>
  public FreeSurferMghColorTable? ColorTable => this.Tags.Where(static t => t.Id == FreeSurferMghTagId.ColorTable)
    .Select(static t => FreeSurferMghColorTable.Read(t.Data, out _)).LastOrDefault();

  /// <summary>The matrix that takes a voxel's column, row and slice to its place, three rows of four numbers.</summary>
  /// <remarks>Without a geometry this is <see cref="FreeSurferMghGeometry.Coronal"/>, as FreeSurfer has it; nibabel turns that volume the other way round.</remarks>
  public double[,] VoxelToRas() => (this.Geometry ?? FreeSurferMghGeometry.Coronal).VoxelToRas(this.Width, this.Height, this.Depth);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (FreeSurferMghHeader.TryParse(FreeSurferMghReader.Peek(header), out var parsed) != null)
      return null;

    return new ImageInfo(
      parsed.Width, parsed.Height, parsed.DataType == FreeSurferMghDataType.UChar ? 8 : 16, "Grayscale",
      FreeSurferMghReader.IsGzip(header) ? "GZip" : "None", checked(parsed.Depth * parsed.ActualFrames));
  }

  /// <summary>How many slices there are in all frames together.</summary>
  public static int ImageCount(FreeSurferMghFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked(file.Depth * file.Frames);
  }

  /// <summary>Draws the first slice of the first frame.</summary>
  public static RawImage ToRawImage(FreeSurferMghFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice, the slices of the first frame first.</summary>
  public static RawImage ToRawImage(FreeSurferMghFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var count = checked(file.Width * file.Height);
    var size = FreeSurferMghHeader.BytesPerVoxel(file.DataType);
    var slice = file.Voxels.AsSpan(checked(index * count * size), count * size);
    var scale = file._scale ??= _Scale.Of(file);
    var entries = new List<TextMetadataEntry> { new(_DATA_TYPE, file.DataType.ToString()) };

    // What the samples were spread between, without which the numbers could not be told from them.
    if (!scale.IsDirect) {
      entries.Add(new(_LOWEST, scale.Lowest.ToString("R", CultureInfo.InvariantCulture)));
      entries.Add(new(_HIGHEST, scale.Highest.ToString("R", CultureInfo.InvariantCulture)));
    }

    byte[] pixels;
    if (file.DataType is FreeSurferMghDataType.UChar or FreeSurferMghDataType.UShort)
      pixels = slice.ToArray();
    else {
      pixels = new byte[checked(count * 2)];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), scale.Sample(_Value(slice[(i * size)..], file.DataType)));
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = file.DataType == FreeSurferMghDataType.UChar ? PixelFormat.Gray8 : PixelFormat.Gray16,
      PixelData = pixels,
      Metadata = new() { TextEntries = entries },
    };
  }

  /// <summary>The number a voxel holds; of a complex one its magnitude.</summary>
  private static double _Value(ReadOnlySpan<byte> voxel, FreeSurferMghDataType type) => type switch {
    FreeSurferMghDataType.UChar => voxel[0],
    FreeSurferMghDataType.UShort => BinaryPrimitives.ReadUInt16BigEndian(voxel),
    FreeSurferMghDataType.Short => BinaryPrimitives.ReadInt16BigEndian(voxel),
    FreeSurferMghDataType.Int => BinaryPrimitives.ReadInt32BigEndian(voxel),
    FreeSurferMghDataType.FloatComplex => double.Hypot(BinaryPrimitives.ReadSingleBigEndian(voxel), BinaryPrimitives.ReadSingleBigEndian(voxel[sizeof(float)..])),
    _ => BinaryPrimitives.ReadSingleBigEndian(voxel),
  };

  /// <summary>How the numbers of a volume become grey samples.</summary>
  private sealed record _Scale(bool IsDirect, double Lowest, double Highest) {

    public static _Scale Of(FreeSurferMghFile file) {
      if (file.DataType is FreeSurferMghDataType.UChar or FreeSurferMghDataType.UShort)
        return new(true, 0, 0);

      var lowest = double.PositiveInfinity;
      var highest = double.NegativeInfinity;
      var size = FreeSurferMghHeader.BytesPerVoxel(file.DataType);
      for (var at = 0; at <= file.Voxels.Length - size; at += size) {
        var value = _Value(file.Voxels.AsSpan(at), file.DataType);
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }

      if (lowest > highest)
        lowest = highest = 0;

      return new(file.DataType is FreeSurferMghDataType.Int or FreeSurferMghDataType.Short && lowest >= 0 && highest <= ushort.MaxValue, lowest, highest);
    }

    /// <summary>The sample for a number. What is no number has none and is black.</summary>
    public ushort Sample(double value)
      => this.IsDirect ? (ushort)value
        : double.IsNaN(value) || this.Highest <= this.Lowest ? (ushort)0
        : (ushort)Math.Round(Math.Clamp((value - this.Lowest) / (this.Highest - this.Lowest), 0, 1) * ushort.MaxValue);
  }

  /// <summary>Makes a volume of a single slice from a picture's grey samples.</summary>
  /// <remarks>
  /// Volumes have neither colour nor transparency, so colours become grey. Eight bits are written as unsigned bytes,
  /// more as unsigned words, and floating-point samples as they are. A picture that came from a volume gets its type
  /// and, where they were spread, its numbers back.
  /// </remarks>
  public static FreeSurferMghFile FromRawImage(RawImage image) => _FromRawImage(image, false);

  static FreeSurferMghFile IImageFromRawImage<FreeSurferMghFile>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".mgz", StringComparison.OrdinalIgnoreCase) || extension.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));

  private static FreeSurferMghFile _FromRawImage(RawImage image, bool isCompressed) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A volume needs a picture of at least one pixel.", nameof(image));

    var (type, voxels) = _VoxelsOf(image);
    return new() {
      Width = image.Width,
      Height = image.Height,
      DataType = type,
      Voxels = voxels,
      Geometry = FreeSurferMghGeometry.Coronal,
      ScanParameters = new(0, 0, 0, 0, Math.Max(image.Width, image.Height)),
      IsCompressed = isCompressed,
    };
  }

  private static (FreeSurferMghDataType Type, byte[] Voxels) _VoxelsOf(RawImage image) {
    var count = checked(image.Width * image.Height);
    if (image.IsFloatingPoint) {
      // Such samples have no white to scale by; in a voxel they are the number.
      var samples = image.EnsureFormat(PixelFormat.GrayF32).PixelData;
      var numbers = new byte[checked(count * sizeof(float))];
      for (var at = 0; at < numbers.Length; at += sizeof(float))
        BinaryPrimitives.WriteUInt32BigEndian(numbers.AsSpan(at), BinaryPrimitives.ReadUInt32LittleEndian(samples.AsSpan(at)));

      return (FreeSurferMghDataType.Float, numbers);
    }

    FreeSurferMghDataType? type = null;
    double? lowest = null;
    double? highest = null;
    foreach (var (keyword, text, _, _, _) in image.Metadata?.TextEntries ?? [])
      if (keyword.Equals(_DATA_TYPE, StringComparison.OrdinalIgnoreCase))
        type = Enum.GetValues<FreeSurferMghDataType>().Where(t => t.ToString() == text).Select(static t => (FreeSurferMghDataType?)t).FirstOrDefault();
      else if (keyword.Equals(_LOWEST, StringComparison.OrdinalIgnoreCase))
        lowest = _Number(text);
      else if (keyword.Equals(_HIGHEST, StringComparison.OrdinalIgnoreCase))
        highest = _Number(text);

    if (type is not (null or FreeSurferMghDataType.UChar or FreeSurferMghDataType.UShort) && lowest <= highest)
      return _Gather(image, count, type.Value, lowest.Value, highest.Value);

    var isDeep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    if (!isDeep)
      return (FreeSurferMghDataType.UChar, image.EnsureFormat(PixelFormat.Gray8).PixelData[..count]);

    var words = image.EnsureFormat(PixelFormat.Gray16).PixelData[..checked(count * 2)];
    switch (type) {
      case FreeSurferMghDataType.Short when !_HasLargeWord(words):
        return (FreeSurferMghDataType.Short, words);
      case FreeSurferMghDataType.Int: {
        var numbers = new byte[checked(count * sizeof(int))];
        for (var i = 0; i < count; ++i)
          words.AsSpan(i * 2, 2).CopyTo(numbers.AsSpan(i * sizeof(int) + 2));

        return (FreeSurferMghDataType.Int, numbers);
      }
      default:
        return (FreeSurferMghDataType.UShort, words);
    }
  }

  private static double? _Number(string text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && Math.Abs(value) <= float.MaxValue ? value : null;

  private static bool _HasLargeWord(byte[] words) {
    for (var i = 0; i < words.Length; i += 2)
      if (words[i] > sbyte.MaxValue)
        return true;

    return false;
  }

  /// <summary>Turns samples that were spread over a range back into the numbers of the type they were.</summary>
  private static (FreeSurferMghDataType Type, byte[] Voxels) _Gather(RawImage image, int count, FreeSurferMghDataType type, double lowest, double highest) {
    // Of a tensor or a complex number a picture shows only a part, which is a number like any other.
    if (type is FreeSurferMghDataType.Tensor or FreeSurferMghDataType.FloatComplex)
      type = FreeSurferMghDataType.Float;

    var words = image.EnsureFormat(PixelFormat.Gray16).PixelData;
    var size = FreeSurferMghHeader.BytesPerVoxel(type);
    var voxels = new byte[checked(count * size)];
    for (var i = 0; i < count; ++i) {
      var value = lowest + BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)) / (double)ushort.MaxValue * (highest - lowest);
      var target = voxels.AsSpan(i * size);
      switch (type) {
        case FreeSurferMghDataType.Short:
          BinaryPrimitives.WriteInt16BigEndian(target, (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue));
          break;
        case FreeSurferMghDataType.Int:
          BinaryPrimitives.WriteInt32BigEndian(target, (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue));
          break;
        default:
          BinaryPrimitives.WriteSingleBigEndian(target, (float)value);
          break;
      }
    }

    return (type, voxels);
  }
}
