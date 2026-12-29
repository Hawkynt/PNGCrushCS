using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.NetCdf;

namespace FileFormat.Nitf;

/// <summary>A NITF or NSIF file (.ntf, .nitf, .nsf): images from satellites, aircraft and maps, with what is known about them.</summary>
/// <remarks>
/// Converted from GDAL's NITF driver (MIT), which follows MIL-STD-2500 for the file, MIL-STD-188-196 for bi-level
/// images, MIL-STD-188-197 for ARIDPCM, MIL-STD-188-198A for JPEG and MIL-STD-188-199 for vector quantization.
/// <para/>
/// A file has a header and any number of segments: images, graphics, texts and data. Every image is a grid of blocks
/// with one or more bands. All images are read; the other segments are kept but not shown.
/// <para/>
/// Red, green and blue are one colour picture, and any other band is a picture of its own. Tables of colours are
/// applied. Samples without a sign are brought from the bits they use to 8 or 16, so that the brightest one is white;
/// anything else is spread between the lowest and the highest value over sixteen bits. Blocks and pixels that are not
/// there are transparent. <see cref="NitfImage.ReadBand"/> gives the samples themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class NitfFile
  : IImageFormatReader<NitfFile>, IImageToRawImage<NitfFile>, IImageFromRawImage<NitfFile>,
    IImageFormatWriter<NitfFile>, IImageInfoReader<NitfFile>, IMultiImageFileFormat<NitfFile> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "NITF.";

  private const string _VERSION = "Version";
  private const string _TITLE = "Title";
  private const string _CLASSIFICATION = "Classification";
  private const string _DATE = "Date";
  private const string _STATION = "OriginatingStation";
  private const string _ID = "ImageId";
  private const string _IMAGE_TITLE = "ImageTitle";
  private const string _IMAGE_DATE = "ImageDate";
  private const string _SOURCE = "ImageSource";
  private const string _CATEGORY = "Category";
  private const string _COMMENT = "Comment";
  private const string _COMPRESSION = "Compression";
  private const string _INTERLEAVE = "Interleave";
  private const string _BLOCK = "BlockSize";
  private const string _TYPE = "SampleType";
  private const string _BITS = "BitsPerSample";
  private const string _SIGNIFICANT = "SignificantBits";
  private const string _LOWEST = "Lowest";
  private const string _HIGHEST = "Highest";
  private const string _SIZE = "Size";
  private const string _CORNER_SYSTEM = "CornerSystem";
  private const string _CORNERS = "Corners";
  private const string _EXTENSION = "Extension.";

  static string IImageFormatMetadata<NitfFile>.PrimaryExtension => ".ntf";
  static string[] IImageFormatMetadata<NitfFile>.FileExtensions => [".ntf", ".nitf", ".nsf"];
  static FormatCapability IImageFormatMetadata<NitfFile>.Capabilities => FormatCapability.MultiImage;
  static NitfFile IImageFormatReader<NitfFile>.FromSpan(ReadOnlySpan<byte> data) => NitfReader.FromSpan(data);
  static byte[] IImageFormatWriter<NitfFile>.ToBytes(NitfFile file) => NitfWriter.ToBytes(file);

  /// <summary>Whether the file starts with the name of any version of the format, also of one that is not read.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("NITF0"u8) || header.StartsWith("NSIF0"u8) ? true : null;

  internal NitfFile(byte[] content) => this.Content = content;

  /// <summary>The bytes of the file.</summary>
  internal byte[] Content { get; }

  /// <summary>The version of the format.</summary>
  public NitfVersion Version { get; internal init; }

  /// <summary>The title of the file (FTITLE).</summary>
  public string Title { get; internal init; } = "";

  /// <summary>How the file is classified (FSCLAS): U for unclassified, R, C, S or T.</summary>
  public char Classification { get; internal init; }

  /// <summary>When the file was made (FDT), in the digits of the file.</summary>
  public string Date { get; internal init; } = "";

  /// <summary>Who made the file (OSTAID).</summary>
  public string OriginatingStation { get; internal init; } = "";

  /// <summary>The extensions of the header.</summary>
  public IReadOnlyList<NitfExtension> Extensions { get; internal init; } = [];

  /// <summary>The images.</summary>
  public IReadOnlyList<NitfImage> Images { get; internal init; } = [];

  /// <summary>How many images the header lists, of which not all are there while only the beginning of a file is looked at.</summary>
  internal int ImageSegmentCount { get; init; }

  /// <summary>How many graphics, labels, texts and data segments there are, which are kept but not shown.</summary>
  public int OtherSegmentCount { get; internal init; }

  /// <summary>Makes a file.</summary>
  /// <param name="images">What its images are made of.</param>
  /// <param name="version">The version of the format: 2.0, 2.1 or NSIF 1.0.</param>
  /// <param name="title">The title of up to 80 characters.</param>
  /// <param name="classification">How the file and its images are classified.</param>
  /// <param name="date">When the file was made, or nothing for a date that is always the same.</param>
  /// <param name="originatingStation">Who made the file, in up to 10 characters.</param>
  /// <param name="extensions">Extensions for the header.</param>
  public static NitfFile Create(
    IReadOnlyList<NitfImageDefinition> images, NitfVersion version = NitfVersion.Nitf21, string title = "", char classification = 'U',
    string date = "", string originatingStation = "", IReadOnlyList<NitfExtension>? extensions = null) {
    ArgumentNullException.ThrowIfNull(images);
    return _Assemble([.. images.Select(static i => (i, _RasterOf(i)))], version, title, classification, date, originatingStation, extensions ?? []);
  }

  private static NitfFile _Assemble(
    IReadOnlyList<(NitfImageDefinition Definition, NitfRaster Raster)> images, NitfVersion version, string title, char classification,
    string date, string originatingStation, IReadOnlyList<NitfExtension> extensions)
    => NitfReader.FromBytes(NitfWriter.Assemble(
      version, title, classification, date, originatingStation, extensions,
      [.. images.Select(i => NitfWriter.Segment(i.Definition, i.Raster, version, classification))],
      images.Select(static i => NitfWriter.LevelOf(i.Raster.Width, i.Raster.Height)).DefaultIfEmpty(3).Max()));

  private static NitfRaster _RasterOf(NitfImageDefinition definition) {
    var (count, bits, type) = (checked(definition.Width * definition.Height), definition.BitsPerSample, definition.SampleType);
    ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(bits, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(bits, 64);
    var isComplex = type == NitfSampleType.Complex;
    if (definition.Bands.Count < 1 || definition.Bands.Any(b => b.Length != (isComplex ? 2L : 1L) * count))
      throw new ArgumentException($"Every band needs {definition.Width}x{definition.Height} samples.", nameof(definition));

    var missing = new bool[count];
    for (var i = 0; i < count; ++i)
      missing[i] = definition.Bands.All(b => double.IsNaN(b[i]));

    var size = NitfRaster.SizeOf(bits);
    var (least, most) = type == NitfSampleType.Signed ? (-Math.Pow(2, bits - 1), Math.Pow(2, bits - 1) - 1) : (0, Math.Pow(2, bits) - 1);
    var planes = definition.Bands.Select(band => {
      var plane = new byte[count * size];
      for (var i = 0; i < count; ++i) {
        if (missing[i])
          continue;

        var value = band[i];
        if (type is not (NitfSampleType.Real or NitfSampleType.Complex) && (!(value >= least && value <= most) || value != Math.Floor(value)))
          throw new ArgumentException($"{value.ToString(CultureInfo.InvariantCulture)} is no {(type == NitfSampleType.Signed ? "signed " : "")}whole number of {bits} bits.", nameof(definition));

        NitfRaster.Put(plane, size, i, isComplex
          ? (ulong)BitConverter.SingleToUInt32Bits((float)value) << 32 | BitConverter.SingleToUInt32Bits((float)band[count + i])
          : NitfRaster.BitsOf(value, bits, type));
      }

      return plane;
    }).ToArray();

    return new(definition.Width, definition.Height, size, planes, Array.IndexOf(missing, true) < 0 ? null : missing);
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>A picture: an image, and the one or three of its bands that it shows.</summary>
  private readonly record struct Picture(NitfImage Image, int[] Bands);

  private IReadOnlyList<Picture> _Pictures => field ??= [.. this.Images.Where(static i => i.Refusal == null).SelectMany(_PicturesOf)];

  private static IEnumerable<Picture> _PicturesOf(NitfImage image) {
    var bands = image.Bands;
    if (image.SampleType is NitfSampleType.Unsigned && image.BitsPerSample <= 16) {
      int Band(string name) => Enumerable.Range(0, bands.Count).Where(i => bands[i].Representation.Equals(name, StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(-1).First();
      int[] marked = [Band("R"), Band("G"), Band("B")];
      if (Array.TrueForAll(marked, static b => b >= 0))
        return [new(image, marked)];

      if (bands.Count == 3 && image.Representation is not ("MULTI" or "NODISPLY"))
        return [new(image, [0, 1, 2])];
    }

    return Enumerable.Range(0, bands.Count).Select(b => new Picture(image, [b]));
  }

  /// <summary>The colours of a picture that is one of numbers of colours.</summary>
  private static IReadOnlyList<byte[]>? _PaletteOf(Picture picture)
    => picture is { Bands: [var band], Image: { BitsPerSample: <= 8, SampleType: NitfSampleType.Unsigned } image } && image.Bands[band].LookupTables is { Count: >= 3 } tables && tables[0].Length is >= 1 and <= 256 ? tables : null;

  private static bool _IsEight(Picture picture)
    => picture.Image is { SignificantBits: <= 8, SampleType: NitfSampleType.Unsigned } image && !(image.BitsPerSample <= 8 && picture.Bands.Any(b => image.Bands[b].LookupTables.Count == 2));

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (NitfReader.TryReadHeaders(header) is not { _Pictures: [var first, ..] } file)
      return null;

    var isColor = first.Bands.Length == 3;
    var isIndexed = _PaletteOf(first) != null;

    // Of images whose subheaders are further back than the beginning reaches, one picture each is a safe guess.
    var count = file._Pictures.Count + file.ImageSegmentCount - file.Images.Count;
    return new ImageInfo(first.Image.Width, first.Image.Height, (_IsEight(first) ? 8 : 16) * first.Bands.Length, isIndexed ? "Indexed" : isColor ? "RGB" : "Grayscale", first.Image.CompressionCode, count);
  }

  /// <summary>How many pictures there are.</summary>
  public static int ImageCount(NitfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._Pictures.Count;
  }

  /// <summary>Draws the first picture.</summary>
  public static RawImage ToRawImage(NitfFile file) => ToRawImage(file, 0);

  /// <summary>Draws a picture.</summary>
  public static RawImage ToRawImage(NitfFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (file._Pictures.Count == 0)
      throw new NotSupportedException(file.Images.Select(static i => i.Refusal).FirstOrDefault(static r => r != null)
        ?? $"This NITF file has no image, but {file.OtherSegmentCount} segments with graphics, texts or data.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file._Pictures.Count);
    var picture = file._Pictures[index];
    var raster = picture.Image.Unpack();
    return _PaletteOf(picture) is { } palette ? file._DrawIndexed(picture, raster, palette) : file._Draw(picture, raster);
  }

  private RawImage _DrawIndexed(Picture picture, NitfRaster raster, IReadOnlyList<byte[]> tables) {
    var indices = raster.Planes[picture.Bands[0]][..];
    var colors = tables[0].Length;
    byte[]? alpha = null;
    if (raster.Missing is { } missing) {
      // The pixels that are missing get a number that no other pixel has.
      var isUsed = new bool[256];
      for (var i = 0; i < indices.Length; ++i)
        isUsed[indices[i]] |= !missing[i];

      var free = Array.LastIndexOf(isUsed, false);
      for (var i = 0; i < colors && i <= free; ++i)
        if (!isUsed[i])
          free = i;

      if (free < 0)
        return this._Draw(picture, raster);

      for (var i = 0; i < indices.Length; ++i)
        if (missing[i])
          indices[i] = (byte)free;

      colors = Math.Max(colors, free + 1);
      alpha = new byte[colors];
      alpha.AsSpan().Fill(byte.MaxValue);
      alpha[free] = 0;
    }

    // Numbers beyond the table are black.
    foreach (var value in indices)
      colors = Math.Max(colors, value + 1);
    if (alpha != null && alpha.Length < colors) {
      var length = alpha.Length;
      Array.Resize(ref alpha, colors);
      alpha.AsSpan(length).Fill(byte.MaxValue);
    }

    var palette = new byte[colors * 3];
    for (var i = 0; i < tables[0].Length; ++i)
      for (var c = 0; c < 3; ++c)
        palette[i * 3 + c] = tables[c][i];

    return new() {
      Width = raster.Width,
      Height = raster.Height,
      Format = PixelFormat.Indexed8,
      PixelData = indices,
      Palette = palette,
      PaletteCount = colors,
      AlphaTable = alpha,
      Metadata = new() { TextEntries = this._TextEntries(picture.Image, null) },
    };
  }

  private RawImage _Draw(Picture picture, NitfRaster raster) {
    var image = picture.Image;
    var isEight = _IsEight(picture);
    var isDirect = image.SampleType == NitfSampleType.Unsigned && image.BitsPerSample <= 16;
    var tables = _PaletteOf(picture);
    var colors = tables != null ? 3 : picture.Bands.Length;
    var hasAlpha = raster.Missing != null;
    (double Lowest, double Highest)? range = null;

    double Value(int i) {
      var bits = raster.Bits(picture.Bands[0], i);
      var value = NitfRaster.Number(bits, image.BitsPerSample, image.SampleType);

      // Of a complex number, its length is shown.
      return image.SampleType == NitfSampleType.Complex ? double.Hypot(value, BitConverter.UInt32BitsToSingle((uint)bits)) : value;
    }

    if (!isDirect) {
      var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
      for (var i = 0; i < raster.Count; ++i)
        if (raster.Missing?[i] != true && Value(i) is var value) {
          if (double.IsFinite(value))
            (lowest, highest) = (Math.Min(lowest, value), Math.Max(highest, value));
          else
            hasAlpha = true;
        }

      range = lowest <= highest ? (lowest, highest) : (0, 0);
    }

    // What every sample is drawn as, for as many as there can be.
    ushort[][] shades = isDirect ? [.. Enumerable.Range(0, colors).Select(c => _Shades(image, picture.Bands[tables != null ? 0 : c], isEight, tables?[c]))] : [];
    var size = isEight ? 1 : 2;
    var stride = (colors + (hasAlpha ? 1 : 0)) * size;
    var pixels = new byte[checked(raster.Count * stride)];
    void Put(int at, ushort sample) {
      if (isEight)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);
    }

    for (int i = 0, at = 0; i < raster.Count; ++i, at += stride) {
      if (raster.Missing?[i] == true)
        continue;

      if (isDirect)
        for (var c = 0; c < colors; ++c)
          Put(at + c * size, shades[c][raster.Bits(picture.Bands[tables != null ? 0 : c], i)]);
      else {
        var (value, (lowest, highest)) = (Value(i), range!.Value);
        if (double.IsNaN(value))
          continue;

        // Halved first, so that the span of the largest numbers stays finite.
        var span = highest / 2 - lowest / 2;
        Put(at, span > 0 ? (ushort)Math.Round(Math.Clamp((value / 2 - lowest / 2) / span, 0, 1) * ushort.MaxValue) : (ushort)0);
      }

      if (hasAlpha)
        Put(at + colors * size, ushort.MaxValue);
    }

    return new() {
      Width = raster.Width,
      Height = raster.Height,
      Format = (colors, isEight, hasAlpha) switch {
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
      Metadata = new() { TextEntries = this._TextEntries(image, range) },
    };
  }

  /// <summary>What every sample of a band is drawn as.</summary>
  private static ushort[] _Shades(NitfImage image, int band, bool isEight, byte[]? colors) {
    var result = new ushort[1 << image.BitsPerSample];
    var tables = image.BitsPerSample <= 8 && image.Bands[band].LookupTables is { Count: 1 or 2 } found ? found : null;
    var full = isEight ? byte.MaxValue : ushort.MaxValue;
    var (most, shift) = ((1 << image.SignificantBits) - 1, image.IsLeftJustified ? image.BitsPerSample - image.SignificantBits : 0);
    for (var i = 0; i < result.Length; ++i)
      result[i] = (ushort)(colors != null ? i < colors.Length ? colors[i] * (isEight ? 1 : 257) : 0
        : tables is [var upper, var lower] ? i < upper.Length ? upper[i] << 8 | lower[i] : 0
        : tables is [var table] ? i < table.Length ? table[i] * (isEight ? 1 : 257) : 0
        : Math.Min(full, ((long)(i >> shift) * full + most / 2) / most));

    return result;
  }

  private static string _Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private List<TextMetadataEntry> _TextEntries(NitfImage image, (double Lowest, double Highest)? range) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text)
        entries.Add(new(_KEYWORD_PREFIX + keyword, text));
    }

    Add(_VERSION, this.Version);
    Add(_TITLE, this.Title);
    Add(_CLASSIFICATION, image.Classification == ' ' ? null : image.Classification);
    Add(_DATE, this.Date);
    Add(_STATION, this.OriginatingStation);
    Add(_ID, image.Id);
    Add(_IMAGE_TITLE, image.Title);
    Add(_IMAGE_DATE, image.Date);
    Add(_SOURCE, image.Source);
    Add(_CATEGORY, image.Category);
    foreach (var comment in image.Comments)
      Add(_COMMENT, comment);

    Add("Representation", image.Representation);
    Add(_COMPRESSION, image.Compression);
    Add("CompressionRate", image.CompressionRate);
    if (image.Bands.Count > 1)
      Add(_INTERLEAVE, image.Interleave);
    if (image.BlocksPerRow * image.BlocksPerColumn > 1)
      Add(_BLOCK, $"{image.BlockWidth}x{image.BlockHeight}");

    Add(_TYPE, image.SampleType);
    Add(_BITS, image.BitsPerSample);
    Add(_SIGNIFICANT, image.SignificantBits);
    if (range is { } spread) {
      // What the samples were spread between, without which the numbers could not be told from them.
      Add(_LOWEST, _Text(spread.Lowest));
      Add(_HIGHEST, _Text(spread.Highest));
    }

    // Whatever says where the picture lies only holds as long as it keeps its size.
    Add(_SIZE, $"{image.Width}x{image.Height}");
    if (image.CornerSystem != ' ') {
      Add(_CORNER_SYSTEM, image.CornerSystem);
      Add(_CORNERS, image.CornerText);
    }

    Add("GeoTransform", image.GeoTransform is { } terms ? string.Join(' ', terms.Select(_Text)) : null);
    Add("spatial_ref", image.CoordinateSystem);

    // The tables of CADRG and CIB images point into the file they were in.
    foreach (var (name, data) in image.Extensions)
      if (!name.StartsWith("RPF", StringComparison.Ordinal))
        Add(_EXTENSION + name, data.IsEmpty ? null : Convert.ToBase64String(data.Span));

    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a file of a picture.</summary>
  /// <remarks>
  /// Samples of 8 and 16 bits are written as they are and without compression, colours of a palette with that palette,
  /// and floating-point samples as fractions. Fully transparent pixels become ones that are not there, and any other
  /// opacity is dropped.
  /// A picture that came from a NITF file gets back its version, its place, its texts and extensions, the blocks and
  /// the bits of its samples, and where it was spread to be shown, its numbers. If it was packed, it is packed again
  /// without loss: with bi-level coding if it was so, and otherwise with JPEG 2000 where that is possible.
  /// </remarks>
  public static NitfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A NITF image needs at least one pixel.", nameof(image));

    var texts = (image.Metadata?.TextEntries ?? [])
      .Where(static e => e.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
      .ToLookup(static e => e.Keyword[_KEYWORD_PREFIX.Length..], static e => e.Text, StringComparer.OrdinalIgnoreCase);
    string Text(string key) => texts[key].FirstOrDefault() ?? "";
    T Known<T>(string key, T other) where T : struct, Enum => Enum.TryParse<T>(Text(key), out var value) && Enum.IsDefined(value) ? value : other;

    // Of NITF 1.1, its successor has everything but its room for a long source.
    var version = Known(_VERSION, NitfVersion.Nitf21);
    if (version == NitfVersion.Nitf11)
      version = NitfVersion.Nitf20;

    var isSame = Text(_SIZE) == $"{image.Width}x{image.Height}";
    var (blockWidth, blockHeight) = _Pair(Text(_BLOCK));
    var system = Text(_CORNER_SYSTEM) is [var c] && isSame && (NitfReader.IsNew(version) ? c is 'G' or 'D' or 'N' or 'S' or 'U' : c is 'G' or 'C' or 'U') ? c : ' ';
    var definition = new NitfImageDefinition {
      Width = image.Width,
      Height = image.Height,
      Bands = [],
      Id = Text(_ID),
      Title = Text(_IMAGE_TITLE),
      Date = Text(_IMAGE_DATE),
      Source = Text(_SOURCE),
      Category = Text(_CATEGORY) is { Length: > 0 } category ? category : "VIS",
      Comments = [.. texts[_COMMENT].Take(9)],
      Interleave = Known(_INTERLEAVE, NitfInterleave.Block),
      BlockWidth = blockWidth,
      BlockHeight = blockHeight,
      CornerSystem = system,
      CornerText = system != ' ' && Text(_CORNERS) is { Length: 60 } corners ? corners : "",
      Extensions = isSame ? _ExtensionsOf(texts) : [],
    };

    var raster = _PaletteIndices(image, ref definition) ?? _Samples(image, ref definition, Known(_TYPE, NitfSampleType.Unsigned), Text);
    definition = definition with { Compression = _CompressionFor(definition, raster, Known(_COMPRESSION, NitfCompression.None)) };
    var classification = Text(_CLASSIFICATION) is [var letter] ? letter : 'U';
    return _Assemble([(definition, raster)], version, Text(_TITLE), classification, Text(_DATE), Text(_STATION), []);
  }

  private static (int, int) _Pair(string text)
    => text.Split('x') is [var first, var second] && int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
       && int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out var height) && width is >= 1 and <= 8192 && height is >= 1 and <= 8192 ? (width, height) : (0, 0);

  private static List<NitfExtension> _ExtensionsOf(ILookup<string, string> texts) {
    var result = new List<NitfExtension>();
    var length = 0;
    foreach (var group in texts)
      if (group.Key.StartsWith(_EXTENSION, StringComparison.OrdinalIgnoreCase) && group.Key.Length is > 10 and <= 16)
        foreach (var text in group) {
          var data = new byte[text.Length];
          if (!Convert.TryFromBase64String(text, data, out var size) || (length += size + 11) > 99990)
            continue;

          result.Add(new(group.Key[_EXTENSION.Length..], data.AsMemory(0, size)));
        }

    return result;
  }

  private static NitfCompression _CompressionFor(NitfImageDefinition definition, NitfRaster raster, NitfCompression before) => before switch {
    NitfCompression.None => NitfCompression.None,
    _ when raster.Missing != null || definition.SampleType != NitfSampleType.Unsigned => NitfCompression.None,
    _ when definition.BitsPerSample == 1 => raster.Planes.Length == 1 ? NitfCompression.Bilevel : NitfCompression.None,

    // The numbers of colours are nothing that a wavelet could make smaller.
    _ when definition.Palette != null => NitfCompression.None,
    _ => raster.Planes.Length == 1 && definition.BitsPerSample <= 16 || raster.Planes.Length == 3 && definition.BitsPerSample == 8 ? NitfCompression.Jpeg2000 : NitfCompression.None,
  };

  /// <summary>Takes the numbers of colours of a picture with a palette, or returns <c>null</c> where it has none that NITF could keep.</summary>
  private static NitfRaster? _PaletteIndices(RawImage image, ref NitfImageDefinition definition) {
    if (!image.IsIndexed || image.Format == PixelFormat.Indexed16 || image.Palette is not { Length: >= 3 } palette)
      return null;

    var colors = Math.Clamp(image.PaletteCount, 1, Math.Min(256, palette.Length / 3));
    var isGray = true;
    for (var i = 0; isGray && i < colors; ++i)
      isGray = palette[i * 3] == palette[i * 3 + 1] && palette[i * 3] == palette[i * 3 + 2];
    if (isGray)
      return null;

    var (width, count) = (image.Width, image.Width * image.Height);
    var bits = image.Format switch { PixelFormat.Indexed1 => 1, PixelFormat.Indexed4 => 4, _ => 8 };
    var stride = (width * bits + 7) / 8;
    var indices = new byte[count];
    var missing = new bool[count];
    for (var i = 0; i < count; ++i) {
      var (x, y) = (i % width, i / width);
      var index = bits == 8 ? image.PixelData[i] : image.PixelData[y * stride + x * bits / 8] >> 8 - bits - x * bits % 8 & (1 << bits) - 1;
      indices[i] = (byte)index;
      missing[i] = image.AlphaTable is { } alpha && index < alpha.Length && alpha[index] == 0;
    }

    var raster = new NitfRaster(width, image.Height, 1, [indices], Array.IndexOf(missing, true) < 0 ? null : missing);
    if (raster.Missing != null && NitfWriter.FindPad(raster, 8, NitfSampleType.Unsigned) == null)
      return null;

    definition = definition with { BitsPerSample = 8, Palette = palette[..(colors * 3)] };
    return raster;
  }

  /// <summary>Takes the samples of a picture, as the type they had in a NITF file if it came from one.</summary>
  private static NitfRaster _Samples(RawImage image, ref NitfImageDefinition definition, NitfSampleType type, Func<string, string> text) {
    var (channels, alpha, depth) = NetCdfFile.SamplesOf(image);
    var count = image.Width * image.Height;
    bool[]? missing = null;
    if (alpha != null) {
      missing = Array.ConvertAll(alpha, static a => a == 0);
      if (Array.IndexOf(missing, true) < 0)
        missing = null;
    }

    NitfRaster Raster(int bits, NitfSampleType kind, Func<double, double> convert) {
      var size = NitfRaster.SizeOf(bits);
      return new(image.Width, image.Height, size, Array.ConvertAll(channels, channel => {
        var plane = new byte[count * size];
        for (var i = 0; i < count; ++i)
          NitfRaster.Put(plane, size, i, NitfRaster.BitsOf(convert(channel[i]), bits, kind));

        return plane;
      }), missing);
    }

    if (depth == 32) {
      definition = definition with { BitsPerSample = 32, SampleType = NitfSampleType.Real };
      return Raster(32, NitfSampleType.Real, static v => v);
    }

    double? Number(string key) => double.TryParse(text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
    var (bits, significant) = ((int)(Number(_BITS) ?? 0), (int)(Number(_SIGNIFICANT) ?? 0));
    var full = depth == 8 ? 255d : 65535d;

    // Numbers that were spread to be shown get their range back. The length of a complex number says nothing about its parts.
    if (depth == 16 && channels.Length == 1 && Number(_LOWEST) is { } lowest && Number(_HIGHEST) is { } highest && lowest <= highest) {
      double Spread(double v) => lowest * (1 - v / full) + highest * (v / full);
      if (type is NitfSampleType.Real or NitfSampleType.Complex) {
        bits = type == NitfSampleType.Real && bits == 64 ? 64 : 32;
        definition = definition with { BitsPerSample = bits, SampleType = NitfSampleType.Real };
        return Raster(bits, NitfSampleType.Real, Spread);
      }

      var (least, most) = type == NitfSampleType.Signed ? (-Math.Pow(2, bits - 1), Math.Pow(2, bits - 1) - 1) : (0, Math.Pow(2, bits) - 1);
      if (bits is >= 1 and <= 16 or 32 && lowest >= least && highest <= most) {
        definition = definition with { BitsPerSample = bits, SignificantBits = significant <= bits ? significant : 0, SampleType = type };
        var result = Raster(bits, type, v => Math.Round(Spread(v)));
        if (missing == null || NitfWriter.FindPad(result, bits, type) != null)
          return result;
      }
    }

    // Samples that were brought from fewer bits to all of these go back if none was changed in between.
    if (type == NitfSampleType.Unsigned && bits is >= 1 and <= 16 && significant >= 1 && significant <= bits && (significant <= 8 ? depth == 8 : depth == 16) && significant != depth) {
      var most = (double)((1 << significant) - 1);
      double Back(double v) => Math.Round(v * most / full);
      if (channels.All(c => c.All(v => Math.Floor((Back(v) * full + Math.Floor(most / 2)) / most) == v))) {
        var result = Raster(bits, type, Back);
        if (missing == null || NitfWriter.FindPad(result, bits, type) != null) {
          definition = definition with { BitsPerSample = bits, SignificantBits = significant };
          return result;
        }
      }
    }

    var plain = Raster(depth, NitfSampleType.Unsigned, static v => v);
    definition = definition with { BitsPerSample = depth, SampleType = NitfSampleType.Unsigned };
    if (missing == null || NitfWriter.FindPad(plain, depth, NitfSampleType.Unsigned) != null)
      return plain;

    // Where all 256 shades are taken, sixteen bits have room for one more.
    if (depth == 8) {
      definition = definition with { BitsPerSample = 16 };
      return Raster(16, NitfSampleType.Unsigned, static v => v * 257);
    }

    return plain with { Missing = null };
  }
}
