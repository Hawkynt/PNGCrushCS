using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Vista;

/// <summary>A Vista data file (.v): a tree of attributes and objects with binary data; or a Vista plain file (.vp).</summary>
/// <remarks>
/// Converted from the Vista library 2.2.1 (University of British Columbia, X11-style licence): <c>FileIO.c</c>,
/// <c>ImageType.c</c>, <c>PackData.c</c>, <c>ReadPlain.c</c> and <c>ConvertC.c</c>. See SPEC.md beside this file.
/// <para/>
/// Every band of every image at the top of the tree is an image of its own; the whole tree, other objects and nested
/// images included, is kept and written back.
/// </remarks>
public sealed class VistaFile
  : IImageFormatReader<VistaFile>, IImageToRawImage<VistaFile>, IImageFromRawImage<VistaFile>,
    IImageFormatWriter<VistaFile>, IImageInfoReader<VistaFile>, IMultiImageFileFormat<VistaFile> {

  static string IImageFormatMetadata<VistaFile>.PrimaryExtension => ".v";
  static string[] IImageFormatMetadata<VistaFile>.FileExtensions => [".v", ".vp"];
  static VistaFile IImageFormatReader<VistaFile>.FromSpan(ReadOnlySpan<byte> data) => VistaReader.FromSpan(data);
  static byte[] IImageFormatWriter<VistaFile>.ToBytes(VistaFile file) => VistaWriter.ToBytes(file);

  /// <summary>A Vfile opens with <c>V-data</c>; Vplain has no signature.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("V-data "u8) || header.StartsWith("V-data\t"u8) ? true : null;

  /// <summary>The attributes at the top of the tree.</summary>
  public IReadOnlyList<VistaAttribute> Attributes { get; init; } = [];

  /// <summary>Whether this is a Vista plain file: one image as ASCII numbers.</summary>
  public bool IsPlain { get; init; }

  /// <summary>The images at the top of the tree, in order.</summary>
  public IReadOnlyList<VistaImage> Images => this.Attributes.Select(static a => a.Value).OfType<VistaObject>().Where(static o => o.Type == "image").Select(static o => VistaImage.Of(o)).ToList();

  /// <summary>The pages: an image and its band, or band -1 for an RGB image shown whole.</summary>
  private List<(VistaImage Image, int Band)> _Pages() {
    var pages = new List<(VistaImage, int)>();
    foreach (var image in this.Images)
      if (image.IsRgb)
        pages.Add((image, -1));
      else
        for (var band = 0; band < image.Bands; ++band)
          pages.Add((image, band));

    return pages;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (VistaReader.HeaderImages(header) is not { Count: > 0 } images)
      return null;

    var first = images[0];
    var pages = images.Sum(static i => i.IsRgb ? 1 : i.Bands);
    var (bits, mode) = first.IsRgb ? (24, "RGB") : first.Representation is VistaRepresentation.UByte or VistaRepresentation.Bit ? (8, "Grayscale") : (16, "Grayscale");
    return new(first.Columns, first.Rows, bits, mode, "None", pages);
  }

  public static int ImageCount(VistaFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._Pages().Count;
  }

  public static RawImage ToRawImage(VistaFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(VistaFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var pages = file._Pages();
    if (pages.Count == 0)
      throw new InvalidOperationException("The Vista file holds no image.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, pages.Count);

    var (image, band) = pages[index];
    var (width, height) = (image.Columns, image.Rows);
    var count = width * height;
    if (band < 0) {
      var rgb = new byte[count * 3];
      for (var c = 0; c < 3; ++c)
        for (var i = 0; i < count; ++i)
          rgb[i * 3 + c] = (byte)Math.Clamp(image.Value(c, i / width, i % width), 0, 255);

      return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    }

    switch (image.Representation) {
      case VistaRepresentation.UByte:
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = image.Object.Data.AsSpan(band * count, count).ToArray() };

      case VistaRepresentation.Bit: {
        var greys = new byte[count];
        for (var i = 0; i < count; ++i)
          greys[i] = image.Value(band, i / width, i % width) != 0 ? (byte)255 : (byte)0;

        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = greys };
      }
    }

    var (lowest, highest) = _Range(image);
    var direct = image.Representation is VistaRepresentation.SByte or VistaRepresentation.Short or VistaRepresentation.Long && lowest >= 0 && highest <= ushort.MaxValue;
    var words = new byte[count * 2];
    for (var i = 0; i < count; ++i) {
      var value = image.Value(band, i / width, i % width);
      var sample = direct ? value
        : double.IsNaN(value) || highest <= lowest ? 0
        : Math.Round(Math.Clamp((value - lowest) / (highest - lowest), 0, 1) * ushort.MaxValue);
      BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), (ushort)sample);
    }

    var entries = new List<TextMetadataEntry> { new("Vista.Repn", VistaRepresentations.Name(image.Representation)) };
    if (!direct) {
      entries.Add(new("Vista.Lowest", lowest.ToString("R", CultureInfo.InvariantCulture)));
      entries.Add(new("Vista.Highest", highest.ToString("R", CultureInfo.InvariantCulture)));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Gray16, PixelData = words, Metadata = new() { TextEntries = entries } };
  }

  private static (double Lowest, double Highest) _Range(VistaImage image) {
    var lowest = double.PositiveInfinity;
    var highest = double.NegativeInfinity;
    foreach (var value in image.Values()) {
      if (!double.IsFinite(value))
        continue;

      lowest = Math.Min(lowest, value);
      highest = Math.Max(highest, value);
    }

    return lowest > highest ? (0, 0) : (lowest, highest);
  }

  /// <summary>A file of one image from a picture.</summary>
  /// <remarks>Grey as ubyte, black and white as bit, 16-bit grey as long, floating-point grey as float, colour as three ubyte bands marked RGB.</remarks>
  public static VistaFile FromRawImage(RawImage image) => _FromRawImage(image, false);

  static VistaFile IImageFromRawImage<VistaFile>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".vp", StringComparison.OrdinalIgnoreCase));

  private static VistaFile _FromRawImage(RawImage image, bool isPlain) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A Vista image needs a picture of at least one pixel.", nameof(image));

    var (width, height) = (image.Width, image.Height);
    var count = width * height;
    VistaRepresentation repn;
    double[] values;
    var bands = 1;
    if (image.IsIndexed && image.Palette is { } palette && image.PaletteCount <= 2 && !image.HasAlpha && _IsBlackAndWhite(palette, image.PaletteCount)) {
      repn = VistaRepresentation.Bit;
      var indices = image.EnsureFormat(PixelFormat.Indexed8).PixelData;
      values = Enumerable.Range(0, count).Select(i => palette[indices[i] * 3] == 255 ? 1.0 : 0.0).ToArray();
    } else if (image.Format is PixelFormat.GrayF16 or PixelFormat.GrayF32) {
      repn = VistaRepresentation.Float;
      var floats = image.EnsureFormat(PixelFormat.GrayF32).PixelData;
      values = Enumerable.Range(0, count).Select(i => (double)BinaryPrimitives.ReadSingleLittleEndian(floats.AsSpan(i * 4))).ToArray();
    } else if (image.Format is PixelFormat.Gray16 or PixelFormat.Gray10) {
      repn = VistaRepresentation.Long;
      var words = image.EnsureFormat(PixelFormat.Gray16).PixelData;
      values = Enumerable.Range(0, count).Select(i => (double)BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2))).ToArray();
    } else if (image.Format == PixelFormat.Gray8 || image.IsIndexed && image.Palette is { } grey && _IsGrey(grey, image.PaletteCount)) {
      repn = VistaRepresentation.UByte;
      values = image.EnsureFormat(PixelFormat.Gray8).PixelData[..count].Select(static b => (double)b).ToArray();
    } else {
      repn = VistaRepresentation.UByte;
      bands = 3;
      var rgb = image.EnsureFormat(PixelFormat.Rgb24).PixelData;
      values = new double[count * 3];
      for (var c = 0; c < 3; ++c)
        for (var i = 0; i < count; ++i)
          values[c * count + i] = rgb[i * 3 + c];
    }

    var attributes = VistaImage.Attributes(bands, height, width, repn, colors: bands);
    if (bands == 3)
      attributes.Add(new("color_interp", new VistaText("rgb")));

    var vistaImage = new VistaObject("image", attributes, VistaImage.Pack(repn, values));
    return new() { IsPlain = isPlain && bands == 1, Attributes = [new("image", vistaImage)] };
  }

  private static bool _IsBlackAndWhite(byte[] palette, int colors) {
    for (var i = 0; i < colors; ++i) {
      int r = palette[i * 3], g = palette[i * 3 + 1], b = palette[i * 3 + 2];
      if (!((r | g | b) == 0 || (r & g & b) == 255))
        return false;
    }

    return true;
  }

  private static bool _IsGrey(byte[] palette, int colors) {
    for (var i = 0; i < colors; ++i)
      if (palette[i * 3] != palette[i * 3 + 1] || palette[i * 3] != palette[i * 3 + 2])
        return false;

    return true;
  }
}
