using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.MitsubishiMit;

/// <summary>In-memory representation of a Mitsubishi MIT embroidery file.</summary>
/// <remarks>
/// Mitsubishi's design file: headerless two-byte records, each byte a five-bit magnitude, a sign
/// in bit 7 and two control bits in bits 5 and 6; the four control bits together say what the
/// record does. One unit is 0.2 mm. The format has no magic number; it is recognised by its
/// extension.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class MitsubishiMitFile : IImageFormatReader<MitsubishiMitFile>, IImageToRawImage<MitsubishiMitFile> {

  static string IImageFormatMetadata<MitsubishiMitFile>.PrimaryExtension => ".mit";
  static string[] IImageFormatMetadata<MitsubishiMitFile>.FileExtensions => [".mit"];
  static MitsubishiMitFile IImageFormatReader<MitsubishiMitFile>.FromSpan(ReadOnlySpan<byte> data) => MitsubishiMitReader.FromSpan(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(MitsubishiMitFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Mitsubishi MIT");
  }
}
