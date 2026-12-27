using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ElnaEmd;

/// <summary>In-memory representation of an Elna EMD embroidery file.</summary>
/// <remarks>
/// Elna's design file: a 48-byte header that begins <c>JEMD0</c>, then two-byte signed stitch
/// moves with <c>0x80</c> escapes for jumps, colour changes, trims and the end.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class ElnaEmdFile : IImageFormatReader<ElnaEmdFile>, IImageToRawImage<ElnaEmdFile> {

  static string IImageFormatMetadata<ElnaEmdFile>.PrimaryExtension => ".emd";
  static string[] IImageFormatMetadata<ElnaEmdFile>.FileExtensions => [".emd"];
  static ElnaEmdFile IImageFormatReader<ElnaEmdFile>.FromSpan(ReadOnlySpan<byte> data) => ElnaEmdReader.FromSpan(data);

  /// <summary>Every EMD begins with the ASCII <c>JEMD0</c>.</summary>
  static bool? IImageFormatMetadata<ElnaEmdFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..5].SequenceEqual("JEMD0"u8) ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(ElnaEmdFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Elna EMD");
  }
}
