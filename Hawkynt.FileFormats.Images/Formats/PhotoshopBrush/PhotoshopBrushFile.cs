using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.PhotoshopBrush;

/// <summary>A set of Adobe Photoshop brushes (.abr), versions 1, 2, 6, 7, 9 and 10.</summary>
/// <remarks>
/// Every brush with a sampled tip is a picture, black where it paints. Computed brushes are only numbers: they are kept
/// and written again, but there is no picture of them, and a file with nothing else is refused. The settings, textures
/// and folders of version 6 and up are kept as they are and not interpreted.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gimp)]
public sealed class PhotoshopBrushFile
  : IImageFormatReader<PhotoshopBrushFile>, IImageToRawImage<PhotoshopBrushFile>, IImageFromRawImage<PhotoshopBrushFile>,
    IImageFormatWriter<PhotoshopBrushFile>, IImageInfoReader<PhotoshopBrushFile>, IMultiImageFileFormat<PhotoshopBrushFile> {

  internal const string NameKey = "photoshop-brush-name";
  internal const string SpacingKey = "photoshop-brush-spacing";
  internal const string IdKey = "photoshop-brush-id";

  static string IImageFormatMetadata<PhotoshopBrushFile>.PrimaryExtension => ".abr";
  static string[] IImageFormatMetadata<PhotoshopBrushFile>.FileExtensions => [".abr"];
  static PhotoshopBrushFile IImageFormatReader<PhotoshopBrushFile>.FromSpan(ReadOnlySpan<byte> data) => PhotoshopBrushReader.FromSpan(data);
  static byte[] IImageFormatWriter<PhotoshopBrushFile>.ToBytes(PhotoshopBrushFile file) => PhotoshopBrushWriter.ToBytes(file);

  /// <summary>Whether a known version is followed by the section of the tips, or by a whole and sensible first brush.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => PhotoshopBrushReader.IsBrushSet(header) ? true : null;

  /// <summary>1 and 2 are lists of brushes, 6, 7, 9 and 10 have sections.</summary>
  public int Version { get; init; } = 2;

  /// <summary>Which form the tips of version 6 and up have, 1 or 2; 0 before.</summary>
  public int SubVersion { get; init; }

  /// <summary>The brushes, first to last.</summary>
  public IReadOnlyList<PhotoshopBrushEntry> Brushes { get; init; } = [];

  /// <summary>The sections behind the tips; none in versions 1 and 2.</summary>
  public IReadOnlyList<PhotoshopBrushSection> Sections { get; init; } = [];

  /// <summary>The brushes that are pictures.</summary>
  public IEnumerable<PhotoshopSampledBrush> SampledBrushes => this.Brushes.OfType<PhotoshopSampledBrush>();

  /// <summary>Tells of the first tip without unpacking it, or null where that needs more of the file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => PhotoshopBrushReader.ReadInfo(header);

  /// <summary>How many brushes are pictures.</summary>
  public static int ImageCount(PhotoshopBrushFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.SampledBrushes.Count();
  }

  /// <summary>Draws the first sampled brush.</summary>
  public static RawImage ToRawImage(PhotoshopBrushFile file) => ToRawImage(file, 0);

  /// <summary>Draws a sampled brush.</summary>
  public static RawImage ToRawImage(PhotoshopBrushFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    return (file.SampledBrushes.ElementAtOrDefault(index) ?? throw new ArgumentOutOfRangeException(nameof(index))).Draw();
  }

  /// <summary>Makes a set of one brush.</summary>
  public static PhotoshopBrushFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a set of version 2 with a brush for each picture. Dark paints, white and transparent do not.</summary>
  /// <remarks>
  /// Versions 6 and up need settings for every brush that Adobe never described, so none are made up. Tips get 8 bits,
  /// colours become grey. Name and spacing that came along from a brush are kept.
  /// </remarks>
  public static PhotoshopBrushFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("A set of Photoshop brushes has at least one.", nameof(images));

    return new() { Brushes = [.. images.Select(static (image, i) => _Brush(image, i))] };
  }

  private static PhotoshopSampledBrush _Brush(RawImage image, int index) => new() {
    Miscellaneous = (uint)index,
    Width = image.Width,
    Height = image.Height,
    Name = _Text(image, NameKey) ?? string.Empty,
    Spacing = ushort.TryParse(_Text(image, SpacingKey), NumberStyles.None, CultureInfo.InvariantCulture, out var spacing) ? spacing : PhotoshopBrushEntry.DefaultSpacing,
    PixelData = PhotoshopSampledBrush.Invert(_OnWhite(image).EnsureFormat(PixelFormat.Gray8).PixelData),
  };

  private static RawImage _OnWhite(RawImage image) {
    if (image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Rgb24 or PixelFormat.Bgr24)
      return image;

    var rgba = image.ToRgba32();
    var result = new byte[image.Width * image.Height * 3];
    for (int from = 0, to = 0; to < result.Length; from += 4, to += 3) {
      var alpha = rgba[from + 3];
      for (var i = 0; i < 3; ++i)
        result[to + i] = (byte)((rgba[from + i] * alpha + 255 * (255 - alpha) + 127) / 255);
    }

    return new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgb24, PixelData = result, Metadata = image.Metadata };
  }

  private static string? _Text(RawImage image, string keyword) {
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword == keyword && entry.Text.Length > 0)
        return entry.Text;

    return null;
  }
}
