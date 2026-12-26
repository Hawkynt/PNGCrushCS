using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Tiff;

namespace FileFormat.AperioSvs;

/// <summary>An Aperio SVS whole-slide image: a TIFF or BigTIFF pyramid with a thumbnail, label and macro picture.</summary>
/// <remarks>
/// Nothing is decoded when a file is read: the directories are classified (see <see cref="AperioSvsRole"/>)
/// and the pixels of a level or an associated picture are decoded when asked for. A baseline can run to
/// gigapixels, so <see cref="ToRawImage(AperioSvsFile)"/> hands back the largest level whose raster stays
/// within <see cref="MaxRasterBytes"/>, and <see cref="DecodeRegion"/> reads any rectangle of any level,
/// touching only the tiles it covers. See SPEC.md for the layout, sources and what is refused.
/// </remarks>
[FormatMimeType("image/x-aperio-svs")]
[FormatDetectionPriority(20)]
public sealed class AperioSvsFile :
  IImageFormatReader<AperioSvsFile>, IImageToRawImage<AperioSvsFile>, IImageFromRawImage<AperioSvsFile>,
  IImageFormatWriter<AperioSvsFile>, IMultiImageFileFormat<AperioSvsFile> {

  /// <summary>The largest raster, in bytes, this decodes in one piece.</summary>
  public const long MaxRasterBytes = 256L << 20;

  static string IImageFormatMetadata<AperioSvsFile>.PrimaryExtension => ".svs";
  static string[] IImageFormatMetadata<AperioSvsFile>.FileExtensions => [".svs"];
  static FormatCapability IImageFormatMetadata<AperioSvsFile>.Capabilities => FormatCapability.MultiImage;
  static AperioSvsFile IImageFormatReader<AperioSvsFile>.FromSpan(ReadOnlySpan<byte> data) => AperioSvsReader.FromSpan(data);
  static byte[] IImageFormatWriter<AperioSvsFile>.ToBytes(AperioSvsFile file) => AperioSvsWriter.ToBytes(file);

  /// <summary>Claims a TIFF only when its first directory is tiled and its description starts with "Aperio".</summary>
  static bool? IImageFormatMetadata<AperioSvsFile>.MatchesSignature(ReadOnlySpan<byte> header) => AperioSvsReader.Claims(header);

  private readonly byte[] _data;
  private readonly IReadOnlyList<TiffDirectory> _directories;

  internal AperioSvsFile(byte[] data, IReadOnlyList<AperioSvsImage> images, IReadOnlyList<TiffDirectory> directories, string description) {
    this._data = data;
    this._directories = directories;
    this.Images = images;
    this.Levels = images.Where(i => i.Role == AperioSvsRole.Level).ToArray();
    this.Thumbnail = images.FirstOrDefault(i => i.Role == AperioSvsRole.Thumbnail);
    this.Label = images.FirstOrDefault(i => i.Role == AperioSvsRole.Label);
    this.Macro = images.FirstOrDefault(i => i.Role == AperioSvsRole.Macro);

    var (library, summary, properties) = ParseDescription(description);
    this.ImageLibrary = library;
    this.Summary = summary;
    this.Properties = properties;
  }

  /// <summary>The file's bytes, as read.</summary>
  public ReadOnlyMemory<byte> RawBytes => this._data;

  /// <summary>Every directory, in file order.</summary>
  public IReadOnlyList<AperioSvsImage> Images { get; }

  /// <summary>The pyramid levels, baseline first.</summary>
  public IReadOnlyList<AperioSvsImage> Levels { get; }

  /// <summary>The thumbnail, if the file has one.</summary>
  public AperioSvsImage? Thumbnail { get; }

  /// <summary>The label picture, if the file has one.</summary>
  public AperioSvsImage? Label { get; }

  /// <summary>The macro picture, if the file has one.</summary>
  public AperioSvsImage? Macro { get; }

  /// <summary>The width of the baseline.</summary>
  public int Width => this.Levels[0].Width;

  /// <summary>The height of the baseline.</summary>
  public int Height => this.Levels[0].Height;

  /// <summary>The first line of the baseline's description, such as "Aperio Image Library v10.0.50".</summary>
  public string ImageLibrary { get; }

  /// <summary>The rest of the description's first field: scan size, region, tile size and codec.</summary>
  public string Summary { get; }

  /// <summary>The <c>key = value</c> pairs of the baseline's description, in file order (OpenSlide's <c>aperio.*</c> properties).</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Properties { get; }

  /// <summary>The value of a description property, or <c>null</c>.</summary>
  public string? GetProperty(string key) {
    foreach (var (k, v) in this.Properties)
      if (k == key)
        return v;
    return null;
  }

  /// <summary>Microns per baseline pixel (the <c>MPP</c> property).</summary>
  public double? MicronsPerPixel => _Number(this.GetProperty("MPP"));

  /// <summary>The objective's apparent magnification (the <c>AppMag</c> property).</summary>
  public double? ApparentMagnification => _Number(this.GetProperty("AppMag"));

  /// <summary>How much smaller than the baseline a level is.</summary>
  public double Downsample(int level) => (double)this.Width / this.Levels[level].Width;

  /// <summary>Decodes a whole directory.</summary>
  /// <exception cref="InvalidOperationException">Its raster would exceed <see cref="MaxRasterBytes"/>; use <see cref="DecodeRegion"/>.</exception>
  public RawImage Decode(AperioSvsImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Index < 0 || image.Index >= this.Images.Count || this.Images[image.Index] != image)
      throw new ArgumentException("The image is not one of this file's.", nameof(image));
    if (!this._Fits(image.Index, image.Width, image.Height))
      throw new InvalidOperationException($"A {image.Width} x {image.Height} raster is larger than {MaxRasterBytes} bytes; decode it in regions.");

    return this._Decode(image.Index, null);
  }

  /// <summary>Decodes a rectangle of a pyramid level, reading only the tiles it covers.</summary>
  /// <param name="level">The level, 0 for the baseline.</param>
  /// <param name="x">Left edge in the level's pixels.</param>
  /// <param name="y">Top edge in the level's pixels.</param>
  /// <param name="width">Width in pixels.</param>
  /// <param name="height">Height in pixels.</param>
  public RawImage DecodeRegion(int level, int x, int y, int width, int height) {
    ArgumentOutOfRangeException.ThrowIfNegative(level);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, this.Levels.Count);
    var image = this.Levels[level];
    if (x < 0 || y < 0 || width <= 0 || height <= 0 || x > image.Width - width || y > image.Height - height)
      throw new ArgumentOutOfRangeException(nameof(width), $"The region {x},{y} {width} x {height} does not lie inside the {image.Width} x {image.Height} level.");
    if (!this._Fits(image.Index, width, height))
      throw new InvalidOperationException($"A {width} x {height} region is larger than {MaxRasterBytes} bytes.");

    return this._Decode(image.Index, (x, y, width, height));
  }

  /// <summary>The largest pyramid level that fits in <see cref="MaxRasterBytes"/>, falling back to the thumbnail.</summary>
  /// <exception cref="InvalidDataException">Nothing in the file is small enough to decode in one piece.</exception>
  public static RawImage ToRawImage(AperioSvsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    foreach (var level in file.Levels)
      if (file._Fits(level.Index, level.Width, level.Height))
        return file._Decode(level.Index, null);

    if (file.Thumbnail is { } thumbnail && file._Fits(thumbnail.Index, thumbnail.Width, thumbnail.Height))
      return file._Decode(thumbnail.Index, null);

    throw new InvalidDataException($"No level of this {file.Width} x {file.Height} slide fits in {MaxRasterBytes} bytes.");
  }

  /// <summary>Writes the picture as a lossless JPEG 2000 slide and reads it back.</summary>
  public static AperioSvsFile FromRawImage(RawImage image) => AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(image));

  /// <summary>The number of directories.</summary>
  public static int ImageCount(AperioSvsFile file) => file.Images.Count;

  /// <summary>Decodes one directory, in file order.</summary>
  public static RawImage ToRawImage(AperioSvsFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Images.Count);
    return file.Decode(file.Images[index]);
  }

  /// <summary>Splits an Aperio description into its library line, its summary and its properties.</summary>
  /// <remarks>
  /// The description is <c>|</c>-separated. The first field is the library line and, after a line
  /// break, the summary; every further field is <c>key = value</c> (OpenSlide's Aperio notes).
  /// </remarks>
  internal static (string Library, string Summary, IReadOnlyList<KeyValuePair<string, string>> Properties) ParseDescription(string description) {
    var fields = description.Split('|');
    var head = fields[0];
    var newline = head.IndexOf('\n');
    var library = (newline >= 0 ? head[..newline] : head).TrimEnd('\r', ' ');
    var summary = newline >= 0 ? head[(newline + 1)..].Trim() : string.Empty;

    var properties = new List<KeyValuePair<string, string>>();
    for (var i = 1; i < fields.Length; ++i) {
      var equals = fields[i].IndexOf('=');
      if (equals <= 0)
        continue;
      properties.Add(new(fields[i][..equals].Trim(), fields[i][(equals + 1)..].Trim()));
    }

    return (library, summary, properties);
  }

  private bool _Fits(int index, long width, long height) {
    var directory = this._directories[index];
    var samples = Math.Max(1, directory.Get(TiffConstants.TagSamplesPerPixel, 1));
    var bits = Math.Max(1, directory.Get(TiffConstants.TagBitsPerSample, 8));
    return samples <= 16 && bits <= 64 && width * height * ((samples * bits + 7) / 8) <= MaxRasterBytes;
  }

  private RawImage _Decode(int index, (int X, int Y, int Width, int Height)? region) {
    var picture = TiffImageDecoder.Decode(this._data, this._directories[index], region);
    var format = (picture.SamplesPerPixel, picture.BitsPerSample, picture.SampleFormat) switch {
      (3, 8, 1) => PixelFormat.Rgb24,
      (4, 8, 1) => PixelFormat.Rgba32,
      (1, 8, 1) when picture.Photometric == TiffConstants.PhotometricMinIsBlack => PixelFormat.Gray8,
      _ => throw new InvalidDataException(
        $"A slide directory of {picture.SamplesPerPixel} samples of {picture.BitsPerSample} bits (photometric {picture.Photometric}) is not one this reads."),
    };

    return new() { Width = picture.Width, Height = picture.Height, Format = format, PixelData = picture.PixelData };
  }

  private static double? _Number(string? text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
