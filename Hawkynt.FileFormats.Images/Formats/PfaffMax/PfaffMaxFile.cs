using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.PfaffMax;

/// <summary>In-memory representation of a Pfaff MAX embroidery file.</summary>
/// <remarks>
/// A 0xD5-byte header opening with <c>VCSM</c>, a 32-bit stitch count and eight-byte absolute
/// records, a 24-bit X and Y each followed by a byte. Every record is a stitch; the format as read
/// names no colours, jumps or trims. Stitches are kept and drawn in the file's own unit, which
/// pyembroidery scales by 1.235 into tenths of a millimetre. Read-only: the one other writer,
/// libembroidery's, puts the side bytes before the coordinates and writes no stitch count, so it
/// disagrees with every reader including its own. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x56, 0x43, 0x53, 0x4D])]
[FormatMimeType("application/x-pfaff-max")]
public sealed class PfaffMaxFile : IImageFormatReader<PfaffMaxFile>, IImageToRawImage<PfaffMaxFile> {

  /// <summary>Where the stitch count is.</summary>
  public const int StitchCountOffset = 0xD5;

  static string IImageFormatMetadata<PfaffMaxFile>.PrimaryExtension => ".max";
  static string[] IImageFormatMetadata<PfaffMaxFile>.FileExtensions => [".max"];
  static PfaffMaxFile IImageFormatReader<PfaffMaxFile>.FromSpan(ReadOnlySpan<byte> data) => PfaffMaxReader.FromSpan(data);

  /// <summary>The header in front of the stitch count, as stored.</summary>
  public byte[] Header { get; init; } = [];

  /// <summary>The needle path in the file's unit, Y pointing down: pyembroidery's list before its 1.235 scaling.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>MAX names no colours as read: the design is drawn in the fallback palette's first thread.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(PfaffMaxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "MAX");
  }
}
