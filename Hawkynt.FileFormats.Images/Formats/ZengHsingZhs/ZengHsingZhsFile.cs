using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZengHsingZhs;

/// <summary>In-memory representation of a Zeng Hsing ZHS embroidery file.</summary>
/// <remarks>
/// Zeng Hsing's design file: a header that begins <c>HSING11</c> and holds the offsets of its stitch
/// block and its thread block, the thread block a list of 24-bit colours followed by text naming
/// each thread's chart, description and catalogue number.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class ZengHsingZhsFile : IImageFormatReader<ZengHsingZhsFile>, IImageToRawImage<ZengHsingZhsFile> {

  static string IImageFormatMetadata<ZengHsingZhsFile>.PrimaryExtension => ".zhs";
  static string[] IImageFormatMetadata<ZengHsingZhsFile>.FileExtensions => [".zhs"];
  static ZengHsingZhsFile IImageFormatReader<ZengHsingZhsFile>.FromSpan(ReadOnlySpan<byte> data) => ZengHsingZhsReader.FromSpan(data);

  /// <summary>Every ZHS begins with the ASCII <c>HSING11</c>.</summary>
  static bool? IImageFormatMetadata<ZengHsingZhsFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 7 && header[..7].SequenceEqual("HSING11"u8) ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(ZengHsingZhsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Zeng Hsing ZHS");
  }
}
