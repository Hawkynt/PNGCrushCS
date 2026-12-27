using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.EltacExy;

/// <summary>In-memory representation of an Eltac EXY embroidery file.</summary>
/// <remarks>
/// Eltac's design file: a 256-byte header, whose first half is ASCII zeros, then Tajima DST stitch
/// records. Eltac numbers its files, so a design is usually an <c>.e00</c>, <c>.e01</c> or
/// <c>.e02</c>. The FXY header is the same, so the header alone does not tell the two apart.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class EltacExyFile : IImageFormatReader<EltacExyFile>, IImageToRawImage<EltacExyFile> {

  static string IImageFormatMetadata<EltacExyFile>.PrimaryExtension => ".exy";
  static string[] IImageFormatMetadata<EltacExyFile>.FileExtensions => [".exy", ".e00", ".e01", ".e02"];
  static EltacExyFile IImageFormatReader<EltacExyFile>.FromSpan(ReadOnlySpan<byte> data) => EltacExyReader.FromSpan(data);

  /// <summary>The header's first half is ASCII zeros in EXY and FXY alike; not enough to claim a file.</summary>
  static bool? IImageFormatMetadata<EltacExyFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => EltacExyReader.LooksLikeHeader(header) ? null : false;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(EltacExyFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Eltac EXY");
  }
}
