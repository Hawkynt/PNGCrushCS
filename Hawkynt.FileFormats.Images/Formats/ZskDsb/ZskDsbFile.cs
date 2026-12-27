using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZskDsb;

/// <summary>In-memory representation of a ZSK DSB embroidery file.</summary>
/// <remarks>
/// ZSK's DSB design file: the 512-byte Tajima DST text header, then ZSK "B" records, control byte
/// first. The header is DST's, so the first 64 bytes cannot tell a DSB from a DST; the records
/// after it can, and <see cref="IImageFormatMetadata{TSelf}.MatchesSignature"/> answers only when
/// it is shown enough of them.
/// </remarks>
[FormatDetectionPriority(179)]
public sealed class ZskDsbFile : IImageFormatReader<ZskDsbFile>, IImageToRawImage<ZskDsbFile> {

  static string IImageFormatMetadata<ZskDsbFile>.PrimaryExtension => ".dsb";
  static string[] IImageFormatMetadata<ZskDsbFile>.FileExtensions => [".dsb"];
  static ZskDsbFile IImageFormatReader<ZskDsbFile>.FromSpan(ReadOnlySpan<byte> data) => ZskDsbReader.FromSpan(data);

  /// <summary>A DST header followed by records that read as "B" records and not as DST's.</summary>
  static bool? IImageFormatMetadata<ZskDsbFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => FileFormat.ZskDsz.ZskDszReader.ClassifyRecords(header) == FileFormat.ZskDsz.ZskDszReader.RecordKind.B ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  /// <summary>The header fields with their two-letter keys, in file order.</summary>
  public System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> HeaderFields { get; init; } = [];

  public static RawImage ToRawImage(ZskDsbFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "ZSK DSB");
  }
}
