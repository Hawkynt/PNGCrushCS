using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Dst;

/// <summary>In-memory representation of a Tajima DST embroidery file.</summary>
/// <remarks>
/// A DST is a 512-byte text header followed by three-byte needle moves, each a balanced-ternary
/// delta of at most 121 units of 0.1 mm per axis. It holds a path rather than a raster, so reading
/// draws the path and writing digitizes pixels into stitches the way the PES writer does. The format
/// carries no thread colours of its own; the extended header's <c>TC:</c> lines name them where a
/// writer chose to, and the reader falls back to a fixed palette where it did not.
/// <para/>
/// The canvas is the extent of the stitch list together with the start point, the origin every
/// DST's moves are counted from. That is the frame the header's <c>+X</c>/<c>-X</c>/<c>+Y</c>/<c>-Y</c>
/// distances describe, so <see cref="ReadImageInfo"/> can state it without decoding a stitch.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMimeType("application/x-dst")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class DstFile :
  IImageFormatReader<DstFile>, IImageToRawImage<DstFile>,
  IImageFromRawImage<DstFile>, IImageFormatWriter<DstFile>, IImageInfoReader<DstFile> {

  /// <summary>The fixed size of the text header in front of the stitch records.</summary>
  public const int HeaderSize = 512;

  /// <summary>The longest move one record can make along either axis: 81 + 27 + 9 + 3 + 1.</summary>
  public const int MaximumStep = 121;

  /// <summary>
  /// The largest canvas, in pixels, a stitch list may need before drawing it is refused rather
  /// than attempted. The bound every embroidery format draws under: a few flipped bits in a small
  /// file cannot make a decode take more memory than a viewer grants one.
  /// </summary>
  public const long MaximumCanvasPixels = Embroidery.EmbroideryCanvas.MaximumCanvasPixels;

  static string IImageFormatMetadata<DstFile>.PrimaryExtension => ".dst";
  static string[] IImageFormatMetadata<DstFile>.FileExtensions => [".dst"];
  static DstFile IImageFormatReader<DstFile>.FromSpan(ReadOnlySpan<byte> data) => DstReader.FromSpan(data);

  /// <summary>DST has no magic number; the header's first two fields are its signature.</summary>
  /// <remarks>
  /// Every writer seen starts with <c>LA:</c> (the label) and puts <c>ST:</c> (the stitch count) at
  /// the start of the next line. Requiring both keeps a text file that merely begins with "LA:" out.
  /// </remarks>
  static bool? IImageFormatMetadata<DstFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => DstReader.LooksLikeHeader(header) ? true : null;

  /// <summary>The design name from the <c>LA:</c> field.</summary>
  public string Label { get; init; } = "Untitled";

  /// <summary>The needle path, as pyembroidery reads it: trims recovered, Y pointing down.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>Thread colours from the extended header's <c>TC:</c> lines, in colour-change order.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  /// <summary>The extended header's <c>AU:</c> field, or null when absent.</summary>
  public string? Author { get; init; }

  /// <summary>The extended header's <c>CP:</c> field, or null when absent.</summary>
  public string? Copyright { get; init; }

  /// <summary>
  /// <c>MX:</c>, the X of the last point of the previous file of a multi-volume design; zero for a
  /// design in one file.
  /// </summary>
  public int PreviousEndX { get; init; }

  /// <summary><c>MY:</c>, the counterpart of <see cref="PreviousEndX"/>, in DST's own upward sense.</summary>
  public int PreviousEndY { get; init; }

  /// <summary><c>PD:</c>, the previous file of a multi-volume design; <c>******</c> when there is none.</summary>
  public string PreviousFile { get; init; } = "******";

  /// <summary>Header fields with a prefix this type has no property for, in file order.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> ExtraFields { get; init; } = [];

  /// <summary>What <c>ST:</c> said: the number of records, the end record included.</summary>
  /// <remarks>Informational only. The writer counts what it writes.</remarks>
  public int StatedRecordCount { get; init; }

  /// <summary>What <c>CO:</c> said: the number of colour changes.</summary>
  public int StatedColorChanges { get; init; }

  /// <summary>What <c>+X:</c> said: the furthest the design reaches right of the start point.</summary>
  public int StatedPlusX { get; init; }

  /// <summary>What <c>-X:</c> said: the furthest the design reaches left of the start point.</summary>
  public int StatedMinusX { get; init; }

  /// <summary>What <c>+Y:</c> said: the furthest the design reaches up from the start point.</summary>
  public int StatedPlusY { get; init; }

  /// <summary>What <c>-Y:</c> said: the furthest the design reaches down from the start point.</summary>
  public int StatedMinusY { get; init; }

  /// <summary>What <c>AX:</c> said: the X of the last point, relative to the start.</summary>
  public int StatedEndX { get; init; }

  /// <summary>What <c>AY:</c> said: the Y of the last point, relative to the start, upward.</summary>
  public int StatedEndY { get; init; }

  /// <summary>The leftmost column of the canvas: the stitches' least X, or the start point if further left.</summary>
  public int MinX => this._Bounds().MinX;

  /// <summary>The top row of the canvas.</summary>
  public int MinY => this._Bounds().MinY;

  /// <summary>The rightmost column of the canvas.</summary>
  public int MaxX => this._Bounds().MaxX;

  /// <summary>The bottom row of the canvas.</summary>
  public int MaxY => this._Bounds().MaxY;

  /// <summary>The canvas width the drawn path needs.</summary>
  public int Width => checked(this.MaxX - this.MinX + 1);

  /// <summary>The canvas height the drawn path needs.</summary>
  public int Height => checked(this.MaxY - this.MinY + 1);

  /// <summary>Reads the canvas size from the header extents alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!DstReader.LooksLikeHeader(header) || header.Length < HeaderSize)
      return null;

    var fields = DstReader.ReadHeaderFields(header[..HeaderSize]);
    if (!_Extent(fields, "+X", out var plusX) || !_Extent(fields, "-X", out var minusX)
        || !_Extent(fields, "+Y", out var plusY) || !_Extent(fields, "-Y", out var minusY))
      return null;

    var width = (long)plusX + minusX + 1;
    var height = (long)plusY + minusY + 1;
    if (width > int.MaxValue || height > int.MaxValue)
      return null;

    return new((int)width, (int)height, 24, "Rgb24", "None");
  }

  private static bool _Extent(List<KeyValuePair<string, string>> fields, string key, out int value) {
    foreach (var (name, text) in fields)
      if (name == key)
        return DstReader.TryParseNumber(text, out value) && value >= 0;

    value = 0;
    return false;
  }

  public static RawImage ToRawImage(DstFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!DstRenderer.Sews(file))
      throw new ArgumentException("DST file carries no stitches.", nameof(file));

    var width = file.Width;
    var height = file.Height;
    if ((long)width * height > MaximumCanvasPixels)
      throw new ArgumentException($"DST design needs a {width}x{height} canvas, more than the {MaximumCanvasPixels} pixels this reader draws.", nameof(file));

    return new RawImage {
      Width = width,
      Height = height,
      Format = PixelFormat.Rgb24,
      PixelData = DstRenderer.Render(file),
    };
  }

  public static DstFile FromRawImage(RawImage image) => DstRasterDigitizer.FromRawImage(image);

  public static byte[] ToBytes(DstFile file) => DstWriter.ToBytes(file);

  private (int MinX, int MinY, int MaxX, int MaxY) _Bounds() {
    if (this._bounds is { } known && ReferenceEquals(known.Source, this.Stitches))
      return known.Bounds;

    // The start point belongs to the frame: every move is counted from it and the header extents
    // are distances from it.
    var minX = 0;
    var minY = 0;
    var maxX = 0;
    var maxY = 0;
    foreach (var stitch in this.Stitches) {
      minX = Math.Min(minX, stitch.X);
      minY = Math.Min(minY, stitch.Y);
      maxX = Math.Max(maxX, stitch.X);
      maxY = Math.Max(maxY, stitch.Y);
    }

    var bounds = (minX, minY, maxX, maxY);
    this._bounds = (this.Stitches, bounds);
    return bounds;
  }

  private (IReadOnlyList<DstStitch> Source, (int MinX, int MinY, int MaxX, int MaxY) Bounds)? _bounds;
}
