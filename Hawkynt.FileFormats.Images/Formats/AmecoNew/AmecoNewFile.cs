using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.AmecoNew;

/// <summary>In-memory representation of an Ameco NEW embroidery file.</summary>
/// <remarks>
/// Ameco's design file: a two-byte stitch count, then three-byte records of X and Y magnitudes and
/// a control byte that carries their signs. The format has no magic number; it is recognised by
/// its extension.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class AmecoNewFile : IImageFormatReader<AmecoNewFile>, IImageToRawImage<AmecoNewFile> {

  static string IImageFormatMetadata<AmecoNewFile>.PrimaryExtension => ".new";
  static string[] IImageFormatMetadata<AmecoNewFile>.FileExtensions => [".new"];
  static AmecoNewFile IImageFormatReader<AmecoNewFile>.FromSpan(ReadOnlySpan<byte> data) => AmecoNewReader.FromSpan(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(AmecoNewFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Ameco NEW");
  }
}
