using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.JanomeJpx;

/// <summary>In-memory representation of a Janome JPX embroidery file.</summary>
/// <remarks>
/// Janome's JPX design file: a header holding the offset of the stitch block and a list of
/// Janome thread-chart indices, then Janome's two-byte signed moves with <c>0x80</c> escapes. The
/// extension is shared with JPEG 2000 (JPX) pictures, which carry a signature of their own.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class JanomeJpxFile : IImageFormatReader<JanomeJpxFile>, IImageToRawImage<JanomeJpxFile> {

  static string IImageFormatMetadata<JanomeJpxFile>.PrimaryExtension => ".jpx";
  static string[] IImageFormatMetadata<JanomeJpxFile>.FileExtensions => [".jpx"];
  static JanomeJpxFile IImageFormatReader<JanomeJpxFile>.FromSpan(ReadOnlySpan<byte> data) => JanomeJpxReader.FromSpan(data);

  /// <summary>Whether the header's stitch offset and colour count are plausible for the file.</summary>
  static bool? IImageFormatMetadata<JanomeJpxFile>.MatchesContent(ReadOnlySpan<byte> data)
    => JanomeJpxReader.LooksLikeJpx(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  /// <summary>The Janome thread-chart index of each colour, in sewing order.</summary>
  /// <remarks>The file names no colours of its own; pyembroidery gives these threads random colours.</remarks>
  public System.Collections.Generic.IReadOnlyList<int> ColorIndices { get; init; } = [];

  public static RawImage ToRawImage(JanomeJpxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Janome JPX");
  }
}
