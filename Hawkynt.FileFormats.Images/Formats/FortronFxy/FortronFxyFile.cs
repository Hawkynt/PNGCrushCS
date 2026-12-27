using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.FortronFxy;

/// <summary>In-memory representation of a Fortron FXY embroidery file.</summary>
/// <remarks>
/// Fortron's design file: the same 256-byte header as Eltac EXY, then ZSK "Z" stitch records as
/// in DSZ. Fortron numbers its files, so a design is usually an <c>.f00</c>, <c>.f01</c> or
/// <c>.f02</c>.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class FortronFxyFile : IImageFormatReader<FortronFxyFile>, IImageToRawImage<FortronFxyFile> {

  static string IImageFormatMetadata<FortronFxyFile>.PrimaryExtension => ".fxy";
  static string[] IImageFormatMetadata<FortronFxyFile>.FileExtensions => [".fxy", ".f00", ".f01", ".f02"];
  static FortronFxyFile IImageFormatReader<FortronFxyFile>.FromSpan(ReadOnlySpan<byte> data) => FortronFxyReader.FromSpan(data);

  /// <summary>The header's first half is ASCII zeros in EXY and FXY alike; not enough to claim a file.</summary>
  static bool? IImageFormatMetadata<FortronFxyFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => FileFormat.EltacExy.EltacExyReader.LooksLikeHeader(header) ? null : false;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(FortronFxyFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Fortron FXY");
  }
}
