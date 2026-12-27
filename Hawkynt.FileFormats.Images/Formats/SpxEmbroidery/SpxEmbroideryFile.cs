using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.SpxEmbroidery;

/// <summary>In-memory representation of a SPX embroidery file.</summary>
/// <remarks>
/// The SPX embroidery design file: a header that begins <c>%spx%</c>, then nine-byte records of
/// big-endian 16-bit moves. Only stitches are understood; the reading pyembroidery knows ends
/// without an end command. The extension is shared with Spectrum 512 Extended pictures; the
/// header tells them apart.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class SpxEmbroideryFile : IImageFormatReader<SpxEmbroideryFile>, IImageToRawImage<SpxEmbroideryFile> {

  static string IImageFormatMetadata<SpxEmbroideryFile>.PrimaryExtension => ".spx";
  static string[] IImageFormatMetadata<SpxEmbroideryFile>.FileExtensions => [".spx"];
  static SpxEmbroideryFile IImageFormatReader<SpxEmbroideryFile>.FromSpan(ReadOnlySpan<byte> data) => SpxEmbroideryReader.FromSpan(data);

  /// <summary>Every SPX design begins with the ASCII <c>%spx%</c>.</summary>
  static bool? IImageFormatMetadata<SpxEmbroideryFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..5].SequenceEqual("%spx%"u8) ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(SpxEmbroideryFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "SPX");
  }
}
