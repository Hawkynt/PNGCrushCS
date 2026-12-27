using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Toyota10o;

/// <summary>In-memory representation of a Toyota 10o embroidery file.</summary>
/// <remarks>
/// Toyota's (also Barudan-compatible "10o") design file: headerless three-byte records, a control
/// byte followed by unsigned Y and X magnitudes whose signs the control carries. Toyota machines
/// write a companion <c>.00o</c> file beside it, which holds nothing needed to draw the design.
/// The format has no magic number; it is recognised by its extension.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class Toyota10oFile : IImageFormatReader<Toyota10oFile>, IImageToRawImage<Toyota10oFile> {

  static string IImageFormatMetadata<Toyota10oFile>.PrimaryExtension => ".10o";
  static string[] IImageFormatMetadata<Toyota10oFile>.FileExtensions => [".10o"];
  static Toyota10oFile IImageFormatReader<Toyota10oFile>.FromSpan(ReadOnlySpan<byte> data) => Toyota10oReader.FromSpan(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(Toyota10oFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Toyota 10o");
  }
}
