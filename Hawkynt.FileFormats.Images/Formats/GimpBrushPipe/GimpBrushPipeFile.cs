using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.GimpBrushPipe;

/// <summary>A GIMP brush pipe (.gih), also called image hose or animated brush: brushes that take turns while painting.</summary>
/// <remarks>
/// A line with the name and a line with the number of brushes and <see cref="GimpBrushPipeParameters"/> are followed by
/// the brushes, each as in a <c>.gbr</c> file. Every brush is a picture, shown as GIMP opens it: what paints is black in
/// a mask, so the stored bytes come out inverted, and a coloured brush has its mask as opacity.
/// </remarks>
[FormatMimeType("image/x-gimp-gih")]
[VerifiedBy(ConformanceOracle.Gimp)]
public sealed class GimpBrushPipeFile
  : IImageFormatReader<GimpBrushPipeFile>, IImageToRawImage<GimpBrushPipeFile>, IImageFromRawImage<GimpBrushPipeFile>,
    IImageFormatWriter<GimpBrushPipeFile>, IImageInfoReader<GimpBrushPipeFile>, IMultiImageFileFormat<GimpBrushPipeFile> {

  /// <summary>The spacing of brushes made from pictures, the one GIMP's export offers.</summary>
  public const int DefaultSpacing = 20;

  /// <summary>The name of pipes and brushes made from pictures that bring none.</summary>
  private const string _DEFAULT_NAME = "Untitled";

  // GIMP attaches the first three to a picture it opens from a pipe, under these names.
  private const string _NAME_KEY = "gimp-brush-pipe-name";
  private const string _SPACING_KEY = "gimp-brush-pipe-spacing";
  private const string _PARAMETERS_KEY = "gimp-brush-pipe-parameters";
  private const string _CELL_NAME_KEY = "gimp-brush-name";

  static string IImageFormatMetadata<GimpBrushPipeFile>.PrimaryExtension => ".gih";

  /// <summary>Giga Paint screens of the C64 have the same extension; the text lines and the first brush tell them apart.</summary>
  static string[] IImageFormatMetadata<GimpBrushPipeFile>.FileExtensions => [".gih"];
  static GimpBrushPipeFile IImageFormatReader<GimpBrushPipeFile>.FromSpan(ReadOnlySpan<byte> data) => GimpBrushPipeReader.FromSpan(data);
  static byte[] IImageFormatWriter<GimpBrushPipeFile>.ToBytes(GimpBrushPipeFile file) => GimpBrushPipeWriter.ToBytes(file);

  /// <summary>Whether two lines of text and the header of a brush open the file.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => GimpBrushPipeReader.IsPipe(header) ? true : null;

  /// <summary>The pipe's name.</summary>
  public string Name { get; init; } = _DEFAULT_NAME;

  /// <summary>What the second line says behind the number of brushes, as it stands there; empty in files from before GIMP 1.2.</summary>
  public string ParameterText { get; init; } = string.Empty;

  /// <summary>The brushes, first to last.</summary>
  public IReadOnlyList<GimpBrushPipeCell> Cells { get; init; } = [];

  /// <summary>The parameters. Without any, GIMP goes through the brushes one after the other.</summary>
  public GimpBrushPipeParameters Parameters => this.ParameterText.Length > 0
    ? GimpBrushPipeParameters.Parse(this.ParameterText)
    : new() { CellCount = this.Cells.Count, Dimensions = [new(this.Cells.Count, "incremental")] };

  /// <summary>Tells of the first brush without unpacking it, or null where that needs more of the file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => GimpBrushPipeReader.ReadInfo(header);

  /// <summary>How many brushes there are.</summary>
  public static int ImageCount(GimpBrushPipeFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Cells.Count;
  }

  /// <summary>Draws the first brush.</summary>
  public static RawImage ToRawImage(GimpBrushPipeFile file) => ToRawImage(file, 0);

  /// <summary>Draws a brush.</summary>
  public static RawImage ToRawImage(GimpBrushPipeFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var cell = file.Cells[index];
    List<TextMetadataEntry> texts = [
      new(_NAME_KEY, file.Name),
      new(_SPACING_KEY, cell.Spacing.ToString(CultureInfo.InvariantCulture)),
    ];
    if (file.ParameterText.Length > 0)
      texts.Add(new(_PARAMETERS_KEY, file.ParameterText));
    if (!string.IsNullOrEmpty(cell.Name))
      texts.Add(new(_CELL_NAME_KEY, cell.Name));

    return cell.Draw(new() { TextEntries = texts });
  }

  /// <summary>Makes a pipe of one brush.</summary>
  public static GimpBrushPipeFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a pipe with a brush for each picture: grey ones as masks, all others in colour with their opacity.</summary>
  /// <remarks>
  /// Name, spacing and parameters that came along from a pipe are kept; the parameters only where they are for as many
  /// brushes. Otherwise GIMP picks the brushes at random, as its export proposes.
  /// </remarks>
  public static GimpBrushPipeFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("A brush pipe has at least one brush.", nameof(images));

    var parameters = _Text(images[0], _PARAMETERS_KEY);
    if (parameters == null || GimpBrushPipeParameters.Parse(parameters).CellCount != images.Count)
      parameters = new GimpBrushPipeParameters {
        CellCount = images.Count,
        CellWidth = images.Max(static image => image.Width),
        CellHeight = images.Max(static image => image.Height),
        Dimensions = [new(images.Count, "random")],
      }.ToString();

    return new() {
      Name = _Text(images[0], _NAME_KEY) ?? _DEFAULT_NAME,
      ParameterText = parameters,
      Cells = [.. images.Select(_Cell)],
    };
  }

  private static GimpBrushPipeCell _Cell(RawImage image) {
    var isGrey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray10 or PixelFormat.Gray16 or PixelFormat.GrayF16 or PixelFormat.GrayF32;
    var samples = image.EnsureAnyFormat(isGrey ? PixelFormat.Gray8 : PixelFormat.Rgba32).PixelData;
    return new() {
      Width = image.Width,
      Height = image.Height,
      Kind = isGrey ? GimpBrushPipeCellKind.Mask : GimpBrushPipeCellKind.Color,
      Name = _Text(image, _CELL_NAME_KEY) ?? _DEFAULT_NAME,
      Spacing = int.TryParse(_Text(image, _SPACING_KEY), NumberStyles.None, CultureInfo.InvariantCulture, out var spacing) ? spacing : DefaultSpacing,
      PixelData = isGrey ? GimpBrushPipeCell.Invert(samples) : samples[..],
    };
  }

  private static string? _Text(RawImage image, string keyword) {
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword == keyword && entry.Text.Length > 0)
        return entry.Text;

    return null;
  }
}
