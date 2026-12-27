using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.GunoldStc;

/// <summary>In-memory representation of a Gunold STC embroidery file.</summary>
/// <remarks>
/// Gunold's design file: a 40-byte text header, <c>DESIGN:</c> with the name and
/// <c>STITCHES:</c> with the count, then three-byte records of signed X and Y and a control byte.
/// The extension is shared with ST True Color pictures; the header tells them apart.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class GunoldStcFile : IImageFormatReader<GunoldStcFile>, IImageToRawImage<GunoldStcFile> {

  static string IImageFormatMetadata<GunoldStcFile>.PrimaryExtension => ".stc";
  static string[] IImageFormatMetadata<GunoldStcFile>.FileExtensions => [".stc"];
  static GunoldStcFile IImageFormatReader<GunoldStcFile>.FromSpan(ReadOnlySpan<byte> data) => GunoldStcReader.FromSpan(data);

  /// <summary>Every STC begins with the ASCII <c>DESIGN:</c>.</summary>
  static bool? IImageFormatMetadata<GunoldStcFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 7 && header[..7].SequenceEqual("DESIGN:"u8) ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(GunoldStcFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Gunold STC");
  }
}
