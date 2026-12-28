using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Gif;
using FileFormat.Jpeg;
using FileFormat.Jpeg2000;
using FileFormat.Png;
using FileFormat.Tiff;

namespace FileFormat.Pds4;

/// <summary>A product of NASA's Planetary Data System, version 4: an XML label (.xml, .lblx) and the files beside it that it describes.</summary>
/// <remarks>
/// Built from GDAL's <c>pds4dataset.cpp</c> (MIT), the PDS4 Common and Display dictionaries, and pds4_tools (BSD).
/// <para/>
/// The label says which files there are, where in them which array lies, along which axes and of what elements, and
/// which elements stand for no measurement. Browse products and thumbnails have pictures of other formats instead.
/// <para/>
/// Every band of every array is a picture, and so is every picture of another format. The three bands of an image are
/// one picture in colour, and where the label names three of many as red, green and blue, that picture comes before
/// the bands. Unscaled bytes are shown as they are, whole values from 0 to 65535 as grey of sixteen bits, and anything
/// else is spread between the lowest and highest value of the picture over sixteen bits. Elements without data are
/// transparent, saturated ones black or white. <see cref="Pds4Array.ReadBand"/> always gives the elements themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class Pds4File
  : IImageFormatReader<Pds4File>, IImageToRawImage<Pds4File>, IImageFromRawImage<Pds4File>,
    IImageFormatWriter<Pds4File>, IImageInfoReader<Pds4File>, IMultiImageFileFormat<Pds4File> {

  internal const string DataExtension = ".img";

  static string IImageFormatMetadata<Pds4File>.PrimaryExtension => ".xml";
  static string[] IImageFormatMetadata<Pds4File>.FileExtensions => [".xml", ".lblx"];
  static FormatCapability IImageFormatMetadata<Pds4File>.Capabilities => FormatCapability.MultiImage;
  static Pds4File IImageFormatReader<Pds4File>.FromSpan(ReadOnlySpan<byte> data) => Pds4Reader.FromSpan(data);
  static Pds4File IImageFormatReader<Pds4File>.FromFile(FileInfo file) => Pds4Reader.FromFile(file);
  static byte[] IImageFormatWriter<Pds4File>.ToBytes(Pds4File file) => Pds4Writer.ToBytes(file);
  static void IImageFormatWriter<Pds4File>.WriteCompanions(Pds4File file, FileInfo target) => Pds4Writer.WriteCompanions(file, target);

  /// <summary>Whether the bytes open with a product in the PDS4 namespace that can have images, behind any comment.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => Pds4Label.IsStart(header) ? true : null;

  /// <summary>The arrays and pictures in the order of the label, either a <see cref="Pds4Array"/> or a <see cref="Pds4EncodedImage"/> each.</summary>
  private readonly List<object> _contents;

  private readonly XDocument _document;

  internal Pds4File(XDocument document, byte[] label, IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<string> missingFiles, List<object> contents) {
    (this._document, this.Label, this.Files, this.MissingFiles, this._contents) = (document, label, files, missingFiles, contents);
    this.Arrays = [.. contents.OfType<Pds4Array>()];
    this.EncodedImages = [.. contents.OfType<Pds4EncodedImage>()];
  }

  /// <summary>Makes a product of one array.</summary>
  /// <param name="width">How many columns there are.</param>
  /// <param name="height">How many rows there are.</param>
  /// <param name="bands">The elements of each band as they are stored, top row first. NaN becomes <paramref name="missing"/> where that is given.</param>
  /// <param name="type">What the elements are stored as. Complex numbers are not written.</param>
  /// <param name="scalingFactor">What every element is multiplied by to get its value.</param>
  /// <param name="valueOffset">What is added to every element, after the multiplication, to get its value.</param>
  /// <param name="missing">The number that stands for no data, or <c>null</c> for none.</param>
  /// <param name="unit">The unit of the values, or <c>null</c> to state none.</param>
  /// <param name="interleave">In which order the elements of several bands lie.</param>
  /// <param name="dataFileName">The file beside the label that the elements go into.</param>
  /// <param name="label">The text of an observational product whose description is taken over: everything but its files, or <c>null</c> for a description that leaves all open.</param>
  /// <param name="identifier">What other parts of the label call the array.</param>
  public static Pds4File Create(
    int width, int height, IReadOnlyList<double[]> bands, Pds4DataType type, double scalingFactor = 1, double valueOffset = 0, double? missing = null,
    string? unit = null, Pds4Interleave interleave = Pds4Interleave.BandSequential, string dataFileName = "image" + DataExtension, string? label = null, string identifier = "image") {
    ArgumentNullException.ThrowIfNull(bands);
    ArgumentNullException.ThrowIfNull(dataFileName);
    ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(bands.Count, 1, nameof(bands));
    if (!Enum.IsDefined(type) || Pds4Elements.IsComplex(type))
      throw new ArgumentOutOfRangeException(nameof(type), type, "Such elements are not written.");
    if (!Enum.IsDefined(interleave))
      throw new ArgumentOutOfRangeException(nameof(interleave), interleave, "There is no such order.");
    if (!double.IsFinite(scalingFactor) || !double.IsFinite(valueOffset))
      throw new ArgumentException("Scaling factor and value offset have to be numbers.");
    if (missing is { } constant && !Pds4Elements.Fits(type, constant))
      throw new ArgumentOutOfRangeException(nameof(missing), missing, $"This is no element of type {type}.");
    if (!Pds4Reader.IsPlainName(dataFileName))
      throw new ArgumentException($"\"{dataFileName}\" is not the name of a file beside the label.", nameof(dataFileName));

    var size = Pds4Elements.SizeOf(type);
    var total = (Int128)width * height * bands.Count * size;
    if (total > Array.MaxLength)
      throw new ArgumentException($"An array of {width}x{height} elements in {bands.Count} band(s) is too large.");

    var data = new byte[(int)total];
    var isReversed = Pds4Elements.IsHighByteFirst(type);
    var (bandStride, lineStride, sampleStride) = interleave switch {
      Pds4Interleave.BandSequential => ((long)width * height, (long)width, 1L),
      Pds4Interleave.LineInterleaved => (width, (long)width * bands.Count, 1),
      _ => (1, (long)width * bands.Count, bands.Count),
    };
    for (var band = 0; band < bands.Count; ++band) {
      var elements = bands[band];
      if (elements.Length != (long)width * height)
        throw new ArgumentException($"Band {band + 1} has {elements.Length} elements for {width}x{height}.", nameof(bands));

      for (var i = 0; i < elements.Length; ++i) {
        var element = double.IsNaN(elements[i]) ? missing ?? double.NaN : elements[i];
        if (!Pds4Elements.Fits(type, element))
          throw new ArgumentException($"{element} is no element of type {type}.", nameof(bands));

        var (row, column) = Math.DivRem(i, width);
        var at = data.AsSpan((int)((band * bandStride + row * lineStride + column * sampleStride) * size), size);
        Pds4Elements.Store(at, type, element);
        if (isReversed)
          at.Reverse();
      }
    }

    var text = Pds4Writer.Label(width, height, bands.Count, type, scalingFactor, valueOffset, missing, unit, interleave, dataFileName, data, label, identifier);
    return Pds4Reader.FromParts(text, new Dictionary<string, byte[]> { [dataFileName] = data });
  }

  /// <summary>The bytes of the label.</summary>
  public byte[] Label { get; }

  /// <summary>The files with arrays and pictures by their names. Those with nothing but tables or texts are not among them.</summary>
  public IReadOnlyDictionary<string, byte[]> Files { get; }

  /// <summary>The names of files with arrays or pictures that were not there. What they hold is not among those of the product.</summary>
  public IReadOnlyList<string> MissingFiles { get; }

  /// <summary>The arrays of the product.</summary>
  public IReadOnlyList<Pds4Array> Arrays { get; }

  /// <summary>The pictures the product stores as files of other formats.</summary>
  public IReadOnlyList<Pds4EncodedImage> EncodedImages { get; }

  /// <summary>The kind of product, such as <c>Product_Observational</c>.</summary>
  public string Product => this._document.Root!.Name.LocalName;

  /// <summary>What the archive calls the product, or <c>null</c> where the label does not say.</summary>
  public string? LogicalIdentifier => this._document.Root.TextAt("Identification_Area", "logical_identifier");

  /// <summary>The title of the product, or <c>null</c> where it has none.</summary>
  public string? Title => this._document.Root.TextAt("Identification_Area", "title");

  /// <summary>Where the images lie on their map as GDAL's six terms, in metres, or <c>null</c> where the label describes no map.</summary>
  /// <remarks>A pixel's upper left corner is at x = [0] + column · [1] + row · [2] and y = [3] + column · [4] + row · [5].</remarks>
  public double[]? GeoTransform => Pds4Map.GeoTransformOf(this._document.Root!);

  /// <summary>Reads what the label alone says of the first picture.</summary>
  /// <returns>Size and depth, or <c>null</c> where the label is cut off or describes no array.</returns>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (Pds4Reader.TryReadArrays(header) is not [var first, ..] arrays)
      return null;

    var isColor = Pds4Picture.BandsOf(first, 0).Length == 3;
    return new ImageInfo(
      first.Width, first.Height, (first.IsPlainBytes ? 8 : 16) * (isColor ? 3 : 1), isColor ? "RGB" : "Grayscale", "None",
      (int)Math.Min(arrays.Sum(static a => (long)Pds4Picture.CountOf(a)), int.MaxValue));
  }

  /// <summary>How many pictures the arrays and the pictures of other formats make together.</summary>
  public static int ImageCount(Pds4File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._contents.Aggregate(0, static (sum, c) => checked(sum + _CountOf(c)));
  }

  private static int _CountOf(object content) => content is Pds4Array array ? Pds4Picture.CountOf(array) : 1;

  /// <summary>Draws the first picture of the product.</summary>
  public static RawImage ToRawImage(Pds4File file) => ToRawImage(file, 0);

  /// <summary>Draws one picture of the product.</summary>
  public static RawImage ToRawImage(Pds4File file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    var rest = index;
    foreach (var content in file._contents) {
      var count = _CountOf(content);
      if (rest < count)
        return content is Pds4Array array ? Pds4Picture.Draw(array, rest, file._document) : file._Decode((Pds4EncodedImage)content);

      rest -= count;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"The product has {index - rest} picture(s).");
  }

  private RawImage _Decode(Pds4EncodedImage image) {
    var data = this.Files[image.DataFileName];
    if (image.Offset != 0 || image.Length is { } length && length != data.Length)
      data = data.AsSpan((int)image.Offset, (int)(image.Length ?? data.Length - image.Offset)).ToArray();

    return image.Standard switch {
      "GIF" => GifFile.ToRawImage(GifReader.FromBytes(data)),
      "JPEG" => JpegFile.ToRawImage(JpegReader.FromBytes(data)),
      "PNG" => PngFile.ToRawImage(PngReader.FromBytes(data)),
      "TIFF" => TiffFile.ToRawImage(TiffReader.FromBytes(data)),
      _ => Jpeg2000File.ToRawImage(Jpeg2000Reader.FromBytes(data)),
    };
  }

  /// <summary>Makes a product of a picture, with the elements in <c>image.img</c>.</summary>
  /// <remarks>
  /// Grey pictures become an <c>Array_2D_Image</c> and colours an <c>Array_3D_Image</c> of three bands. A product has
  /// no opacity: fully transparent pixels become the missing constant, and partly transparent ones are stored as any
  /// other. A picture that came from a product gets its description, its data type and its values back.
  /// </remarks>
  public static Pds4File FromRawImage(RawImage image) => Pds4Picture.ToProduct(image, "image" + DataExtension);

  /// <summary>Makes a product of a picture, with the elements in an <c>.img</c> file named as the label.</summary>
  public static Pds4File FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return Pds4Picture.ToProduct(image, Path.ChangeExtension(target.Name, DataExtension));
  }
}
