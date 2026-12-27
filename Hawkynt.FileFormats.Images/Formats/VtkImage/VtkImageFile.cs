using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>VTK image data: a legacy <c>.vtk</c> file of <c>STRUCTURED_POINTS</c>, or an XML <c>.vti</c> file.</summary>
/// <remarks>
/// A regular grid of points, <see cref="Width"/> × <see cref="Height"/> × <see cref="Depth"/>, with any number of
/// named arrays over the points and over the cells between them. Written from VTK's "VTK File Formats" document,
/// with the details it leaves open (where binary data starts, how XML arrays are compressed) checked against VTK's
/// readers and against VTK 9.7, which read every fixture and every file written here.
/// <para/>
/// Every slice of constant z is a picture, the first row at y = 0. The picture shows the active point array: the
/// array a legacy file gives as <c>SCALARS</c> or <c>COLOR_SCALARS</c>, or the one an XML file names in
/// <c>PointData Scalars</c>, else the first. Bytes of three or four components are colours; other arrays show
/// their first component as grey, as <see cref="VolumeSamples"/> describes.
/// </remarks>
[VerifiedBy(ConformanceOracle.Vtk)]
public sealed class VtkImageFile
  : IImageFormatReader<VtkImageFile>, IImageToRawImage<VtkImageFile>, IImageFromRawImage<VtkImageFile>,
    IImageFormatWriter<VtkImageFile>, IImageInfoReader<VtkImageFile>, IMultiImageFileFormat<VtkImageFile> {

  /// <summary>What the text entries carrying type and range start with.</summary>
  private const string _PREFIX = "VTK.";

  private VolumeSamples.Range? _range;

  static string IImageFormatMetadata<VtkImageFile>.PrimaryExtension => ".vti";
  static string[] IImageFormatMetadata<VtkImageFile>.FileExtensions => [".vti", ".vtk"];
  static VtkImageFile IImageFormatReader<VtkImageFile>.FromSpan(ReadOnlySpan<byte> data) => VtkImageReader.FromSpan(data);
  static byte[] IImageFormatWriter<VtkImageFile>.ToBytes(VtkImageFile file) => VtkImageWriter.ToBytes(file);

  /// <summary>Whether these bytes start a VTK file of an image.</summary>
  /// <remarks>Legacy files of other datasets (meshes, grids) start the same way; they are no images, and refused when read.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.StartsWith(VtkLegacyReader.Magic))
      return _LegacyDataset(header) is null or "STRUCTURED_POINTS" ? true : false;

    // An XML file: the VTKFile element, after at most an XML declaration, comments and blanks.
    var start = header[..Math.Min(header.Length, 1024)];
    if (start.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
      start = start[3..];
    var first = start.IndexOfAnyExcept(" \t\r\n"u8);
    if (first < 0 || !(start[first..].StartsWith("<?xml"u8) || start[first..].StartsWith("<!--"u8) || start[first..].StartsWith("<VTKFile"u8)))
      return null;

    var at = start.IndexOf("<VTKFile"u8);
    if (at < 0)
      return null;

    var tag = start[at..];
    var end = tag.IndexOf((byte)'>');
    var opening = end < 0 ? tag : tag[..end];
    return opening.IndexOf("type=\"ImageData\""u8) >= 0 ? true : opening.IndexOf("type="u8) >= 0 && end >= 0 ? false : null;
  }

  /// <summary>The dataset a legacy header names on its fourth line, or <c>null</c> where the bytes stop before it.</summary>
  private static string? _LegacyDataset(ReadOnlySpan<byte> header) {
    var text = System.Text.Encoding.Latin1.GetString(header[..Math.Min(header.Length, 1024)]);
    var at = text.IndexOf("DATASET", StringComparison.OrdinalIgnoreCase);
    if (at < 0)
      return null;

    var words = text[(at + 7)..].Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    return words.Length > 1 || (words.Length == 1 && text.Length > at + 7 + words[0].Length + 1) ? words[0].ToUpperInvariant() : null;
  }

  /// <summary>Points along x.</summary>
  public int Width { get; init; } = 1;

  /// <summary>Points along y.</summary>
  public int Height { get; init; } = 1;

  /// <summary>Points along z.</summary>
  public int Depth { get; init; } = 1;

  /// <summary>The index of the first point along every axis: the start of <c>EXTENT</c> or <c>WholeExtent</c>.</summary>
  public int[] ExtentStart { get; init; } = [0, 0, 0];

  /// <summary>The distance between points along every axis.</summary>
  public double[] Spacing { get; init; } = [1, 1, 1];

  /// <summary>Where the point of index 0 is.</summary>
  public double[] Origin { get; init; } = [0, 0, 0];

  /// <summary>The direction of the axes, a 3 × 3 matrix row after row; <c>null</c> where the file gives none (the identity).</summary>
  public double[]? Direction { get; init; }

  /// <summary>The title line of a legacy file.</summary>
  public string Title { get; init; } = "";

  /// <summary>The version a legacy file states after <c>DataFile Version</c>, or an XML file in <c>version</c>.</summary>
  public string Version { get; init; } = "";

  /// <summary>The arrays over the points; each has a tuple for every point, x fastest.</summary>
  public IReadOnlyList<VtkDataArray> PointArrays { get; init; } = [];

  /// <summary>The arrays over the cells, of which there are one fewer than points along every axis longer than one.</summary>
  public IReadOnlyList<VtkDataArray> CellArrays { get; init; } = [];

  /// <summary>The lookup tables of a legacy file.</summary>
  public IReadOnlyList<VtkLookupTable> LookupTables { get; init; } = [];

  /// <summary>How the file stored its arrays, and how they are written.</summary>
  public VtkEncoding Encoding { get; init; } = VtkEncoding.XmlAppendedRaw;

  /// <summary>How an XML file compressed its arrays, and how they are written.</summary>
  public VtkCompressor Compressor { get; init; }

  /// <summary>For an XML file: the point array its <c>PointData</c> names as the scalars, if any.</summary>
  public string? ActiveScalars { get; init; }

  /// <summary>The array the pictures show; <c>null</c> where there are no point arrays.</summary>
  public VtkDataArray? ActiveArray
    => this.PointArrays.FirstOrDefault(a => this.ActiveScalars != null && a.Name == this.ActiveScalars)
       ?? this.PointArrays.FirstOrDefault(static a => a.Kind is VtkArrayKind.Scalars or VtkArrayKind.ColorScalars)
       ?? this.PointArrays.FirstOrDefault();

  /// <summary>How many points there are.</summary>
  public long PointCount => (long)this.Width * this.Height * this.Depth;

  /// <summary>The first component of the active array at a point.</summary>
  public double this[int x, int y, int z] {
    get {
      ArgumentOutOfRangeException.ThrowIfNegative(x);
      ArgumentOutOfRangeException.ThrowIfNegative(y);
      ArgumentOutOfRangeException.ThrowIfNegative(z);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, this.Width);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, this.Height);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(z, this.Depth);
      var array = this.ActiveArray ?? throw new InvalidOperationException("The image has no point arrays.");
      return array[((long)z * this.Height + y) * this.Width + x];
    }
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = VtkImageReader.FromSpan(header);
      var array = file.ActiveArray;
      var bits = array is { IsColour: true } ? array.Components * 8 : array is { Type: VolumeSampleType.UInt8 } ? 8 : 16;
      return new(file.Width, file.Height, bits, array is { IsColour: true } ? array.Components == 4 ? "RGBA" : "RGB" : "Grayscale",
        file.Compressor == VtkCompressor.None ? "None" : file.Compressor.ToString(), file.Depth);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>One picture a slice.</summary>
  public static int ImageCount(VtkImageFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Depth;
  }

  /// <summary>Draws the first slice.</summary>
  public static RawImage ToRawImage(VtkImageFile file) => ToRawImage(file, 0);

  /// <summary>Draws the slice of constant z.</summary>
  public static RawImage ToRawImage(VtkImageFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Depth);

    var width = file.Width;
    var height = file.Height;
    var count = checked(width * height);
    var first = (long)index * count;
    var array = file.ActiveArray;
    if (array == null)
      return VolumeSamples.Render(width, height, static _ => 0, new(8, true, 0, 255), _PREFIX, "UInt8");

    if (array.IsColour) {
      var components = array.Components;
      var pixels = array.Data.AsSpan(checked((int)(first * components)), count * components).ToArray();
      return new() { Width = width, Height = height, Format = components == 4 ? PixelFormat.Rgba32 : PixelFormat.Rgb24, PixelData = pixels };
    }

    var range = file._range ??= VolumeSamples.Range.Of(array.Type, Enumerable.Range(0, checked((int)Math.Min(array.TupleCount, file.PointCount))).Select(i => array[i]));
    return VolumeSamples.Render(width, height, i => array[first + i], range, _PREFIX, VtkTypes.ToXml(array.Type == VolumeSampleType.Bit ? VolumeSampleType.UInt8 : array.Type));
  }

  /// <summary>Makes a one-slice image from a picture: colour stays colour, grey becomes one array of numbers.</summary>
  /// <remarks>
  /// Eight-bit grey becomes <c>UInt8</c>, deeper grey <c>UInt16</c>, floating-point samples <c>Float32</c>; a
  /// picture that came from a VTK image gets its type and, where they were spread, its numbers back. RGB and RGBA
  /// pictures become bytes of three and four components.
  /// </remarks>
  public static VtkImageFile FromRawImage(RawImage image) => _FromRawImage(image, VtkEncoding.XmlAppendedRaw);

  static VtkImageFile IImageFromRawImage<VtkImageFile>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".vtk", StringComparison.OrdinalIgnoreCase) ? VtkEncoding.LegacyBinary : VtkEncoding.XmlAppendedRaw);

  static VtkImageFile IImageFromRawImage<VtkImageFile>.FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, target.Extension.Equals(".vtk", StringComparison.OrdinalIgnoreCase) ? VtkEncoding.LegacyBinary : VtkEncoding.XmlAppendedRaw);
  }

  private static VtkImageFile _FromRawImage(RawImage image, VtkEncoding encoding) {
    ArgumentNullException.ThrowIfNull(image);
    var isLegacy = encoding is VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii;
    VtkDataArray array;
    if (!image.IsFloatingPoint && !_IsGrey(image.Format)) {
      var hasAlpha = image.HasAlpha;
      var colour = image.EnsureFormat(hasAlpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24);
      array = new("colour", VolumeSampleType.UInt8, hasAlpha ? 4 : 3, colour.PixelData, isLegacy ? VtkArrayKind.ColorScalars : VtkArrayKind.Scalars);
    } else {
      var (type, values) = VolumeSamples.Gather(image, _PREFIX, static text => VtkTypes.FromXml(text));
      var data = new byte[VolumeSamples.BytesFor(type, values.Length)];
      for (var i = 0; i < values.Length; ++i)
        VolumeSamples.Write(data, i, type, false, values[i], true);
      array = new("scalars", type, 1, data);
    }

    return new() { Width = image.Width, Height = image.Height, Depth = 1, PointArrays = [array], Encoding = encoding, Title = "image", Version = isLegacy ? "3.0" : "0.1", ActiveScalars = array.Name };
  }

  private static bool _IsGrey(PixelFormat format) => format is PixelFormat.Gray8 or PixelFormat.Gray10 or PixelFormat.Gray16;
}
