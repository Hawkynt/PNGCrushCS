using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZskDsz;

/// <summary>In-memory representation of a ZSK DSZ embroidery file.</summary>
/// <remarks>
/// The 512-byte Tajima DST text header, then ZSK "Z" records: Y and X magnitudes and a control
/// byte that carries their signs, needle changes, stops and trims. Gold Thread's GT files are the
/// same layout byte for byte (pyembroidery's <c>GtReader</c> is its DSZ reader without the header
/// fields), so <c>.gt</c> is read here too.
/// <para/>
/// The header is DST's, so the first 64 bytes cannot tell a DSZ from a DST; the records after it
/// can, and <see cref="IImageFormatMetadata{TSelf}.MatchesSignature"/> answers only when it is shown
/// enough of them.
/// </remarks>
[FormatDetectionPriority(179)]
public sealed class ZskDszFile : IImageFormatReader<ZskDszFile>, IImageToRawImage<ZskDszFile> {

  static string IImageFormatMetadata<ZskDszFile>.PrimaryExtension => ".dsz";
  static string[] IImageFormatMetadata<ZskDszFile>.FileExtensions => [".dsz", ".gt"];
  static ZskDszFile IImageFormatReader<ZskDszFile>.FromSpan(ReadOnlySpan<byte> data) => ZskDszReader.FromSpan(data);

  /// <summary>A DST header followed by records that read as "Z" records and not as DST's.</summary>
  static bool? IImageFormatMetadata<ZskDszFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => ZskDszReader.ClassifyRecords(header) == ZskDszReader.RecordKind.Z ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  /// <summary>The header fields with their two-letter keys, in file order.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> HeaderFields { get; init; } = [];

  public static RawImage ToRawImage(ZskDszFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "ZSK DSZ");
  }
}
