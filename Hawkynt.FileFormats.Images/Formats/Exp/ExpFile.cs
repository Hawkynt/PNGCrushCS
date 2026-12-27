using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Exp;

/// <summary>In-memory representation of a Melco Expanded (EXP) embroidery file.</summary>
/// <remarks>
/// Headerless two-byte stitch records with <c>0x80</c> escapes; no thread colours. Reading draws the
/// needle path with the shared fallback colours; writing digitizes pixels the way the PES writer
/// does. See SPEC.md beside this file.
/// </remarks>
[FormatDetectionPriority(2000)]
[FormatMimeType("application/x-exp")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed record ExpFile :
  IImageFormatReader<ExpFile>, IImageToRawImage<ExpFile>, IImageFromRawImage<ExpFile>,
  IImageFormatWriter<ExpFile>, IImageInfoReader<ExpFile> {

  static string IImageFormatMetadata<ExpFile>.PrimaryExtension => ".exp";
  static string[] IImageFormatMetadata<ExpFile>.FileExtensions => [".exp"];
  static ExpFile IImageFormatReader<ExpFile>.FromSpan(ReadOnlySpan<byte> data) => ExpReader.FromSpan(data);

  static bool? IImageFormatMetadata<ExpFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => ExpReader.LooksLikeRecords(header) ? true : null;

  /// <summary>The needle path, as pyembroidery reads it.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = EmbroideryCanvas.Size(ExpReader.FromSpan(header).Stitches);
      return new(width, height, 24, "Rgb24", "None");
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(ExpFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, [], "EXP");
  }

  public static ExpFile FromRawImage(RawImage image) {
    var plan = EmbroideryDigitizer.Digitize(image, "EXP", 10_000, 0, Pec.PecWriter.NamedChart, int.MaxValue);
    return new() { Stitches = plan.ToStitches() };
  }

  public static byte[] ToBytes(ExpFile file) => ExpWriter.ToBytes(file);
}
