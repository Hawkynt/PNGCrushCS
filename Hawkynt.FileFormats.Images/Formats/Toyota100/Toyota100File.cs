using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Toyota100;

/// <summary>In-memory representation of a Toyota 100 embroidery file.</summary>
/// <remarks>
/// Toyota's 100-series design file: headerless four-byte records, a control byte, one unused byte,
/// then X and Y as sign-and-magnitude bytes. Toyota numbers these files, so a design is as often a
/// <c>.101</c> as a <c>.100</c>. The format has no magic number; it is recognised by its extension.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class Toyota100File : IImageFormatReader<Toyota100File>, IImageToRawImage<Toyota100File> {

  static string IImageFormatMetadata<Toyota100File>.PrimaryExtension => ".100";
  static string[] IImageFormatMetadata<Toyota100File>.FileExtensions => [".100", ".101"];
  static Toyota100File IImageFormatReader<Toyota100File>.FromSpan(ReadOnlySpan<byte> data) => Toyota100Reader.FromSpan(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(Toyota100File file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Toyota 100");
  }
}
