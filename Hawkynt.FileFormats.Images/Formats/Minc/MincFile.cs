using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hdf5;
using FileFormat.NetCdf;

namespace FileFormat.Minc;

/// <summary>A volume of the Montreal Neurological Institute (.mnc): scans of a head and what was calculated from them.</summary>
/// <remarks>
/// Converted from nibabel's <c>minc1.py</c> and <c>minc2.py</c> (MIT). What those leave out — defaults, vectors, records,
/// complex numbers, labels and smaller images — follows libminc (MNI's permissive licence).
/// <para/>
/// MINC 1 is a classic netCDF file and MINC 2 an HDF5 file, read by <see cref="NetCdfFile"/> and <see cref="Hdf5File"/>;
/// all they hold stays there and is written again. The last two dimensions are the rows and columns of a picture, in
/// the order of the file, and all others count the pictures. Vectors of three parts are red, green and blue.
/// <para/>
/// Voxels are measurements, so a picture is one way of looking at them. Whole numbers that use all of 8 or 16 bits on
/// one scale are shown as they are stored, and so are those that stand for themselves and lie between 0 and 65535.
/// Anything else is spread by its real values over sixteen bits between the lowest and the highest of the volume, so
/// that slices with scales of their own can be compared. What is outside the valid range is transparent.
/// </remarks>
[VerifiedBy(ConformanceOracle.Nibabel)]
[FormatDetectionPriority(90)]
public sealed class MincFile
  : IImageFormatReader<MincFile>, IImageToRawImage<MincFile>, IImageFromRawImage<MincFile>,
    IImageFormatWriter<MincFile>, IImageInfoReader<MincFile>, IMultiImageFileFormat<MincFile> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "MINC.";

  private const string _VERSION = "Version";

  /// <summary>The real values that the darkest and the brightest sample stand for.</summary>
  private const string _REAL_RANGE = "RealRange";

  /// <summary>The names of the dimensions of slices, rows and columns. Each has an entry with start, step and direction.</summary>
  private const string _DIMENSIONS = "Dimensions";

  static string IImageFormatMetadata<MincFile>.PrimaryExtension => ".mnc";
  static string[] IImageFormatMetadata<MincFile>.FileExtensions => [".mnc", ".mnc2", ".mnc.gz"];
  static FormatCapability IImageFormatMetadata<MincFile>.Capabilities => FormatCapability.MultiImage;
  static MincFile IImageFormatReader<MincFile>.FromSpan(ReadOnlySpan<byte> data) => MincReader.FromSpan(data);
  static byte[] IImageFormatWriter<MincFile>.ToBytes(MincFile file) => MincWriter.ToBytes(file);

  /// <summary>Whether a classic netCDF or an HDF5 file, also under gzip, holds what a MINC volume has to have.</summary>
  /// <remarks>Both containers begin the same whatever they hold, so more than their first bytes is needed to tell.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => MincReader.IsMinc(header) ? true : null;

  /// <summary>Sees a classic netCDF file as a MINC 1 volume.</summary>
  /// <exception cref="InvalidDataException">It is none.</exception>
  public MincFile(NetCdfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    (this.NetCdf, this.Images) = (file, MincReader.ReadImages(file));
  }

  /// <summary>Sees an HDF5 file as a MINC 2 volume.</summary>
  /// <exception cref="InvalidDataException">It is none.</exception>
  public MincFile(Hdf5File file) {
    ArgumentNullException.ThrowIfNull(file);
    (this.Hdf5, this.Images) = (file, MincReader.ReadImages(file));
  }

  /// <summary>1 for a classic netCDF file, 2 for an HDF5 file.</summary>
  public int Version => this.NetCdf != null ? 1 : 2;

  /// <summary>The file a MINC 1 volume is, or <c>null</c>. Patient, study and scan are variables of it.</summary>
  public NetCdfFile? NetCdf { get; }

  /// <summary>The file a MINC 2 volume is, or <c>null</c>. Patient, study and scan are below <c>/minc-2.0/info</c>.</summary>
  public Hdf5File? Hdf5 { get; }

  /// <summary>Whether the file is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The volume, and after it the smaller ones a MINC 2 file may have for quick looks.</summary>
  public IReadOnlyList<MincImage> Images { get; }

  /// <summary>What was done to the volume, a line for each program, or <c>null</c>.</summary>
  public string? History => this.NetCdf?.Attribute("history")?.Text ?? this.Hdf5?.Find("/" + MincReader.Root)?.TextOf("history");

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      if (!MincReader.IsMinc(header))
        return null;

      var file = MincReader.FromSpan(header);
      var image = file.Images[0];
      return image.Pictures == 0 ? null : new ImageInfo(
        image.Width, image.Height, (image.IsEight ? 8 : 16) * image.Channels, image.Channels == 1 ? "Grayscale" : "RGB",
        file.IsCompressed ? "GZip" : image.Compression ?? "None", ImageCount(file));
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      // How bright the voxels are is known only behind them, and here may be only the start.
      return null;
    }
  }

  /// <summary>How many pictures there are: the slices of the volume at all times, and those of its smaller images.</summary>
  public static int ImageCount(MincFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Images.Aggregate(0, static (sum, i) => checked(sum + i.Pictures));
  }

  /// <summary>Draws the first slice.</summary>
  public static RawImage ToRawImage(MincFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice, those of the volume before those of its smaller images.</summary>
  public static RawImage ToRawImage(MincFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (ImageCount(file) == 0)
      throw new InvalidDataException("This MINC volume has no voxels.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var number = 0;
    while (index >= file.Images[number].Pictures)
      index -= file.Images[number++].Pictures;

    return _Draw(file, file.Images[number], index);
  }

  private static RawImage _Draw(MincFile file, MincImage image, int picture) {
    var colors = image.Channels;
    var (isEight, isDirect) = (image.IsEight, image.IsDirect);
    var (lowest, highest) = image.Span;
    var channels = Enumerable.Range(0, colors).Select(c => image.ReadPicture(picture, c, isDirect)).ToArray();
    var count = channels[0].Length;
    var isGap = new bool[count];
    var hasGaps = false;
    for (var i = 0; i < count; ++i)
      hasGaps |= isGap[i] = Array.TrueForAll(channels, c => double.IsNaN(c[i]));

    // Halved first, so that the span of the largest numbers stays finite.
    var span = highest / 2 - lowest / 2;
    var full = isEight ? byte.MaxValue : ushort.MaxValue;
    int Sample(double value) => double.IsNaN(value) ? 0
      : isDirect ? (int)Math.Clamp(value, 0, full)
      : span > 0 ? (int)Math.Round(Math.Clamp((value / 2 - lowest / 2) / span, 0, 1) * full) : 0;

    var size = isEight ? 1 : 2;
    var pixels = new byte[checked(count * (colors + (hasGaps ? 1 : 0)) * size)];
    var to = 0;
    void Put(int sample) {
      if (isEight)
        pixels[to] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(to), (ushort)sample);

      to += size;
    }

    for (var i = 0; i < count; ++i) {
      foreach (var channel in channels)
        Put(Sample(channel[i]));
      if (hasGaps)
        Put(isGap[i] ? 0 : full);
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = (colors, isEight, hasGaps) switch {
        (1, true, false) => PixelFormat.Gray8,
        (1, true, true) => PixelFormat.GrayAlpha16,
        (1, false, false) => PixelFormat.Gray16,
        (1, false, true) => PixelFormat.GrayAlpha32,
        (_, true, false) => PixelFormat.Rgb24,
        (_, true, true) => PixelFormat.Rgba32,
        (_, false, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = _TextEntries(file, image, picture) },
    };
  }

  private static string _Join(params IEnumerable<double> numbers) => string.Join(' ', numbers.Select(static n => n.ToString("R", CultureInfo.InvariantCulture)));

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(MincFile file, MincImage image, int picture) {
    var (lowest, highest) = image.SampleRange;
    var entries = new List<TextMetadataEntry> {
      new(_KEYWORD_PREFIX + _VERSION, file.Version.ToString(CultureInfo.InvariantCulture)),
      new(_KEYWORD_PREFIX + _REAL_RANGE, _Join(lowest, highest)),
    };

    // Rows and columns lie in space, or else the picture is not a slice of it.
    if (image.RowAxis < 0 || image.Dimensions[image.RowAxis] is not { WorldAxis: >= 0, DirectionCosines.Count: 3 } row || image.Dimensions[image.ColumnAxis] is not { WorldAxis: >= 0, DirectionCosines.Count: 3 } column || !_IsSpace(row) || !_IsSpace(column))
      return entries;

    var slice = image.IndicesOf(picture).Where(i => _IsSpace(image.Dimensions[i.Axis])).Select(i => image.Dimensions[i.Axis] with { Start = image.Dimensions[i.Axis].PositionOf(i.Index) }).FirstOrDefault()
      ?? new MincDimension(_space.First(n => n != row.Name && n != column.Name), 1);
    entries.Add(new(_KEYWORD_PREFIX + _DIMENSIONS, $"{slice.Name},{row.Name},{column.Name}"));
    foreach (var dimension in new[] { slice, row, column })
      entries.Add(new(_KEYWORD_PREFIX + dimension.Name, _Join([dimension.Start, dimension.Step, .. dimension.DirectionCosines])));

    return entries;
  }

  private static readonly string[] _space = [MincDimension.Z, MincDimension.Y, MincDimension.X];

  private static bool _IsSpace(MincDimension dimension) => _space.Contains(dimension.Name) && dimension.DirectionCosines.Count == 3;

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a volume of one slice.</summary>
  /// <remarks>
  /// Eight and sixteen bits are stored as they are, floating-point samples too, and colours as vectors. Pixels that are
  /// all transparent become voxels outside the valid range, others opaque. A picture that came from a MINC file gets
  /// its version, its place and the real values its samples stand for back.
  /// </remarks>
  public static MincFile FromRawImage(RawImage image) => _FromRawImage(image, "");

  static MincFile IImageFromRawImage<MincFile>.FromRawImage(RawImage image, string extension) => _FromRawImage(image, extension);

  private static MincFile _FromRawImage(RawImage image, string extension) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A MINC volume needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    // MINC 1 is what every program reads; MINC 2 is written where it is asked for by name or was there before.
    var isCompressed = extension.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
    var isSecond = extension.EndsWith(".mnc2", StringComparison.OrdinalIgnoreCase) || !isCompressed && entries.GetValueOrDefault(_VERSION)?.Trim() == "2";
    var volume = _VolumeOf(image, entries);
    return isSecond ? new(MincWriter.ToHdf5(volume)) : new(MincWriter.ToNetCdf(volume)) { IsCompressed = isCompressed };
  }

  private static double[]? _Numbers(Dictionary<string, string> entries, string key, int count)
    => entries.GetValueOrDefault(key)?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(static t => NetCdfAttribute.TryParse(t, out var v) ? v : double.NaN).ToArray() is { } result
      && result.Length == count && Array.TrueForAll(result, double.IsFinite) ? result : null;

  private static MincWriter.Volume _VolumeOf(RawImage image, Dictionary<string, string> entries) {
    var names = entries.GetValueOrDefault(_DIMENSIONS)?.Split(',');
    if (names is not { Length: 3 } || !_space.All(names.Contains))
      names = _space;

    int[] lengths = [1, image.Height, image.Width];
    var dimensions = names.Select((n, i) => {
      var result = new MincDimension(n, lengths[i]);
      return _Numbers(entries, n, 5) is [var start, var step, .. var cosines] ? result with { Start = start, Step = step, DirectionCosines = cosines } : result;
    }).ToList();

    var (channels, alpha, depth) = NetCdfFile.SamplesOf(image);
    var colors = channels.Length;
    if (colors > 1)
      dimensions.Add(new(MincDimension.VECTOR, colors));

    var isFraction = depth == 32;
    var isGap = alpha == null ? null : Array.ConvertAll(alpha, static a => !(a > 0));
    var hasGaps = isGap != null && Array.IndexOf(isGap, true) >= 0;
    var full = depth == 8 ? byte.MaxValue : ushort.MaxValue;
    var gap = isFraction ? double.NaN : -1;
    var values = new double[checked(channels[0].Length * colors)];
    var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
    for (int i = 0, to = 0; to < values.Length; ++i)
      foreach (var channel in channels) {
        var value = values[to++] = hasGaps && isGap![i] ? gap : channel[i];
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }

    if (isFraction) {
      var range = lowest <= highest ? (lowest, highest) : (0, 0);
      return new(dimensions, NetCdfType.Float, values, range, range);
    }

    // A number below zero needs a type that has some.
    var type = hasGaps ? NetCdfType.Int : depth == 8 ? NetCdfType.Byte : NetCdfType.Short;
    return new(dimensions, type, values, (0, full), _Numbers(entries, _REAL_RANGE, 2) is [var darkest, var brightest] ? (darkest, brightest) : (0, full));
  }
}
