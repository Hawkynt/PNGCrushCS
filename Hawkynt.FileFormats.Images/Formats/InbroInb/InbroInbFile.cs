using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.InbroInb;

/// <summary>In-memory representation of an Inbro INB embroidery file.</summary>
/// <remarks>
/// Inbro's design file: an 8 KiB header, which begins with the design name, then three-byte
/// records of X and Y magnitudes and a control byte that carries their signs. The format has no
/// magic number; it is recognised by its extension.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class InbroInbFile : IImageFormatReader<InbroInbFile>, IImageToRawImage<InbroInbFile> {

  static string IImageFormatMetadata<InbroInbFile>.PrimaryExtension => ".inb";
  static string[] IImageFormatMetadata<InbroInbFile>.FileExtensions => [".inb"];
  static InbroInbFile IImageFormatReader<InbroInbFile>.FromSpan(ReadOnlySpan<byte> data) => InbroInbReader.FromSpan(data);

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(InbroInbFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Inbro INB");
  }
}
