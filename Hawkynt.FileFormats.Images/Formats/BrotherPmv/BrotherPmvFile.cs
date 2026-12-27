using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.BrotherPmv;

/// <summary>In-memory representation of a Brother PMV sewing-machine stitch pattern.</summary>
/// <remarks>
/// Not an embroidery design but a custom utility stitch (MyCustomStitch) for a Brother sewing
/// machine: a 100-byte header, blocks of two-byte points — a six-bit signed step along the seam and a
/// five-bit signed absolute offset across it — and lookup tables for the machine's length and width
/// settings. Points are kept and drawn in the file's own unit, a quarter of a millimetre
/// (pyembroidery scales by 2.5 into tenths). See <c>SPEC.md</c> beside this file.
/// <para/>
/// <see cref="BrotherPmvWriter"/> writes stitch patterns; the format registers no picture writer,
/// because a pattern is one unbroken thread of at most 100 points within about 8 mm across the seam,
/// and no picture digitized into stitches fits that.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x23, 0x50, 0x4D, 0x56])]
[FormatMimeType("application/x-brother-pmv")]
public sealed class BrotherPmvFile : IImageFormatReader<BrotherPmvFile>, IImageToRawImage<BrotherPmvFile> {

  /// <summary>Where the first block starts.</summary>
  public const int HeaderSize = 0x64;

  static string IImageFormatMetadata<BrotherPmvFile>.PrimaryExtension => ".pmv";
  static string[] IImageFormatMetadata<BrotherPmvFile>.FileExtensions => [".pmv"];
  static BrotherPmvFile IImageFormatReader<BrotherPmvFile>.FromSpan(ReadOnlySpan<byte> data) => BrotherPmvReader.FromSpan(data);

  /// <summary>
  /// The points in quarter millimetres, Y pointing down, as pyembroidery reads them before scaling:
  /// every entry a stitch, an end entry last unless the blocks run to the end of the file without
  /// their terminator (pyembroidery adds none then either).
  /// </summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>A pattern names no thread: it is drawn in the fallback palette's first thread.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(BrotherPmvFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "PMV");
  }
}
