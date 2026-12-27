using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.TajimaTbf;

/// <summary>In-memory representation of a Tajima TBF embroidery file.</summary>
/// <remarks>
/// A 1536-byte header that begins <c>3.00</c> (some writers <c>03.00</c>) and carries the DST-style
/// <c>LA:</c> name at 0x80, a 256-entry needle order at 0x10A and the thread colours at 0x20E, then
/// three-byte records of signed X and Y bytes and a command byte. Colour changes are needle changes:
/// the n-th one goes to the n-th needle of the order, and needle n sews the n-th thread.
/// <para/>
/// Writing digitizes a raster the way the DST writer does, one needle per colour.
/// </remarks>
[FormatDetectionPriority(180)]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class TajimaTbfFile :
  IImageFormatReader<TajimaTbfFile>, IImageToRawImage<TajimaTbfFile>,
  IImageFromRawImage<TajimaTbfFile>, IImageFormatWriter<TajimaTbfFile> {

  static string IImageFormatMetadata<TajimaTbfFile>.PrimaryExtension => ".tbf";
  static string[] IImageFormatMetadata<TajimaTbfFile>.FileExtensions => [".tbf"];
  static TajimaTbfFile IImageFormatReader<TajimaTbfFile>.FromSpan(ReadOnlySpan<byte> data) => TajimaTbfReader.FromSpan(data);

  /// <summary>Every TBF begins with the version <c>3.00</c>, padded with spaces, or <c>03.00</c>.</summary>
  static bool? IImageFormatMetadata<TajimaTbfFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => TajimaTbfReader.LooksLikeHeader(header) ? true : null;

  /// <summary>The needle path and the threads the file names, needle n sewing thread n.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(TajimaTbfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Tajima TBF");
  }

  public static TajimaTbfFile FromRawImage(RawImage image) => new() { Pattern = EmbroideryDigitizer.FromRawImage(image, needles: true) };

  public static byte[] ToBytes(TajimaTbfFile file) => TajimaTbfWriter.ToBytes(file);
}
