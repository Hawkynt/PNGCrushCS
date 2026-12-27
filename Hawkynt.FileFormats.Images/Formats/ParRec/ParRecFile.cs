using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.ParRec;

/// <summary>A Philips PAR/REC image: a text header (<c>.PAR</c>) and the pixels beside it (<c>.REC</c>).</summary>
/// <remarks>
/// Converted from nibabel's <c>parrec.py</c> (MIT): the general information lines, the columns of the image
/// lines for versions 4, 4.1 and 4.2, the three scalings and the order nibabel sorts slices into volumes by
/// (slice number within volume number, truncated volumes dropped). nibabel 5.5 read every fixture and every
/// file written here.
/// <para/>
/// Every slice is a picture, in nibabel's order. The pictures show the display values (DV) as
/// <see cref="VolumeSamples"/> describes; <see cref="ValueAt"/> gives any of the three.
/// </remarks>
[VerifiedBy(ConformanceOracle.Nibabel)]
public sealed class ParRecFile
  : IImageFormatReader<ParRecFile>, IImageToRawImage<ParRecFile>, IImageFromRawImage<ParRecFile>,
    IImageFormatWriter<ParRecFile>, IImageInfoReader<ParRecFile>, IMultiImageFileFormat<ParRecFile> {

  /// <summary>What the text entries carrying type and range start with.</summary>
  private const string _PREFIX = "PARREC.";

  /// <summary>The first words of every PAR file.</summary>
  internal static ReadOnlySpan<byte> Magic => "# === DATA DESCRIPTION FILE"u8;

  private VolumeSamples.Range? _range;
  private int[]? _sorted;

  static string IImageFormatMetadata<ParRecFile>.PrimaryExtension => ".par";
  static string[] IImageFormatMetadata<ParRecFile>.FileExtensions => [".par"];
  static ParRecFile IImageFormatReader<ParRecFile>.FromSpan(ReadOnlySpan<byte> data) => ParRecReader.FromSpan(data);
  static ParRecFile IImageFormatReader<ParRecFile>.FromFile(FileInfo file) => ParRecReader.FromFile(file);
  static byte[] IImageFormatWriter<ParRecFile>.ToBytes(ParRecFile file) => ParRecWriter.ToBytes(file);
  static void IImageFormatWriter<ParRecFile>.WriteCompanions(ParRecFile file, FileInfo target) => ParRecWriter.WriteCompanions(file, target);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith(Magic) ? true : null;

  /// <summary>The version the export tool states, such as <c>V4.2</c>.</summary>
  public string Version { get; init; } = "V4.2";

  /// <summary>Every line before the image information, as written; the general information is among them.</summary>
  public IReadOnlyList<string> HeaderLines { get; init; } = [];

  /// <summary>The image information: a line a slice.</summary>
  public IReadOnlyList<ParRecSlice> Slices { get; init; } = [];

  /// <summary>Every line after the image information.</summary>
  public IReadOnlyList<string> TrailerLines { get; init; } = [];

  /// <summary>The REC file.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The name of the REC file beside the PAR file, for writing.</summary>
  public string? RecFileName { get; init; }

  /// <summary>The general information: the <c>. key : value</c> lines of the header, in order.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> GeneralInformation => this.HeaderLines
    .Select(static line => ParRecReader.General(line))
    .Where(static entry => entry != null)
    .Select(static entry => entry!.Value)
    .ToList();

  /// <summary>A general information value by its key, compared without regard to case.</summary>
  public string? General(string key) => this.GeneralInformation.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

  /// <summary>The slices in nibabel's order, truncated volumes left out: indices into <see cref="Slices"/>.</summary>
  public IReadOnlyList<int> SortedSliceIndices => this._sorted ??= ParRecReader.Sort(this);

  /// <summary>Where a slice's pixels start in the REC file.</summary>
  /// <remarks>Its <c>index in REC file</c> where the indices are each slice's place, else its place among the lines.</remarks>
  public long OffsetOf(int slice) {
    var indices = this.Slices.Select(static s => s.IndexInRec).ToArray();
    var isPermutation = indices.Order().SequenceEqual(Enumerable.Range(0, indices.Length));
    var place = isPermutation ? indices[slice] : slice;
    var size = this.Slices[slice].ByteCount;
    return place * size;
  }

  /// <summary>A stored number: pixel (x, y) of a slice, as many bits as the slice says, little-endian, unsigned.</summary>
  public double this[int slice, int x, int y] {
    get {
      var s = this.Slices[slice];
      ArgumentOutOfRangeException.ThrowIfNegative(x);
      ArgumentOutOfRangeException.ThrowIfNegative(y);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, s.Width);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, s.Height);
      var at = this.OffsetOf(slice) + ((long)y * s.Width + x) * (s.PixelBits / 8);
      var data = this.Data.AsSpan(checked((int)at));
      return s.PixelBits switch {
        8 => data[0],
        16 => BinaryPrimitives.ReadUInt16LittleEndian(data),
        32 => BinaryPrimitives.ReadUInt32LittleEndian(data),
        _ => throw new InvalidOperationException($"{s.PixelBits} bits a pixel are not read."),
      };
    }
  }

  /// <summary>A number after one of the scalings.</summary>
  public double ValueAt(int slice, int x, int y, ParRecScaling scaling = ParRecScaling.Display) {
    var value = this[slice, x, y];
    var s = this.Slices[slice];
    return scaling switch {
      ParRecScaling.None => value,
      ParRecScaling.Display => value * s.RescaleSlope + s.RescaleIntercept,
      ParRecScaling.FloatingPoint => (value * s.RescaleSlope + s.RescaleIntercept) / (s.RescaleSlope * s.ScaleSlope),
      _ => throw new ArgumentOutOfRangeException(nameof(scaling)),
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ParRecReader.ParseHeader(header);
      var first = file.Slices[0];
      return new(first.Width, first.Height, first.PixelBits == 8 && file.Slices.All(static s => s.RescaleSlope == 1 && s.RescaleIntercept == 0) ? 8 : 16,
        "Grayscale", "None", file.SortedSliceIndices.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Every slice nibabel keeps.</summary>
  public static int ImageCount(ParRecFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.SortedSliceIndices.Count;
  }

  public static RawImage ToRawImage(ParRecFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice, counted in nibabel's order.</summary>
  public static RawImage ToRawImage(ParRecFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var slice = file.SortedSliceIndices[index];
    var s = file.Slices[slice];
    var isScaled = file.Slices.Any(static t => t.RescaleSlope != 1 || t.RescaleIntercept != 0);
    var bits = file.Slices.Max(static t => t.PixelBits);
    var type = bits == 8 ? VolumeSampleType.UInt8 : bits == 16 ? VolumeSampleType.UInt16 : VolumeSampleType.UInt32;
    var range = file._range ??= VolumeSamples.Range.Of(type, _All(file), isScaled);
    // Scaled numbers are rarely whole; named as doubles, a picture written back keeps them unrounded.
    return VolumeSamples.Render(s.Width, s.Height, i => file.ValueAt(slice, i % s.Width, i / s.Width), range, _PREFIX, isScaled ? nameof(VolumeSampleType.Float64) : type.ToString());
  }

  private static IEnumerable<double> _All(ParRecFile file) {
    foreach (var slice in file.SortedSliceIndices) {
      var s = file.Slices[slice];
      for (var y = 0; y < s.Height; ++y)
        for (var x = 0; x < s.Width; ++x)
          yield return file.ValueAt(slice, x, y);
    }
  }

  /// <summary>Makes a one-slice V4.2 image from a picture's grey samples: 8 or 16 bits, unscaled.</summary>
  /// <remarks>Numbers that do not fit 16 unsigned bits are spread over them, with the slope and intercept that undo it.</remarks>
  public static ParRecFile FromRawImage(RawImage image) => _FromRawImage(image, "image.REC");

  static ParRecFile IImageFromRawImage<ParRecFile>.FromRawImage(RawImage image, string extension) => _FromRawImage(image, extension == ".par" ? "image.rec" : "image.REC");

  static ParRecFile IImageFromRawImage<ParRecFile>.FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, ParRecReader.RecNameFor(target.Name));
  }

  private static ParRecFile _FromRawImage(RawImage image, string recName) {
    var (type, values) = VolumeSamples.Gather(image, _PREFIX, VolumeSamples.Parse);
    var lowest = values.Length == 0 ? 0 : values.Min();
    var highest = values.Length == 0 ? 0 : values.Max();
    var isByte = type == VolumeSampleType.UInt8;
    var isWhole = values.All(static v => v == Math.Round(v)) && lowest >= 0 && highest <= ushort.MaxValue;
    var (slope, intercept) = isWhole || highest <= lowest ? (1.0, isWhole ? 0.0 : lowest) : ((highest - lowest) / ushort.MaxValue, lowest);
    var bits = isByte ? 8 : 16;
    var data = new byte[values.Length * bits / 8];
    for (var i = 0; i < values.Length; ++i) {
      var stored = Math.Clamp(Math.Round((values[i] - intercept) / slope), 0, isByte ? byte.MaxValue : ushort.MaxValue);
      if (isByte)
        data[i] = (byte)stored;
      else
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)stored);
    }

    return ParRecWriter.Template(image.Width, image.Height, bits, slope, intercept, data, recName);
  }
}
