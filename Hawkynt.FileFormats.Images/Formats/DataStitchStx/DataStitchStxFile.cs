using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.DataStitchStx;

/// <summary>In-memory representation of a Data Stitch STX embroidery file.</summary>
/// <remarks>
/// Data Stitch's design file: a header that begins <c>STX1.00</c> or <c>STX1.10</c> and holds the
/// offsets of its colour, unknown and stitch blocks, the stitch block being Melco EXP records. The
/// extension is shared with SBIG CCD images; the header tells them apart.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class DataStitchStxFile : IImageFormatReader<DataStitchStxFile>, IImageToRawImage<DataStitchStxFile> {

  static string IImageFormatMetadata<DataStitchStxFile>.PrimaryExtension => ".stx";
  static string[] IImageFormatMetadata<DataStitchStxFile>.FileExtensions => [".stx"];
  static DataStitchStxFile IImageFormatReader<DataStitchStxFile>.FromSpan(ReadOnlySpan<byte> data) => DataStitchStxReader.FromSpan(data);

  /// <summary>Every STX begins with the ASCII <c>STX1.</c>.</summary>
  static bool? IImageFormatMetadata<DataStitchStxFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..5].SequenceEqual("STX1."u8) ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(DataStitchStxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Data Stitch STX");
  }
}
