using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>In-memory representation of a Pfaff Creative PCS, PCD or PCQ embroidery file.</summary>
/// <remarks>
/// One layout under three names: a version byte, a hoop byte (0 PCD, 1 PCQ, 2 or 3 PCS), a 16-bit
/// colour count, four bytes per colour (RGB and a zero), a 16-bit stitch count and nine-byte absolute
/// records (see <see cref="PfaffRecords"/>). Wilcom writes byte-identical files under all three names,
/// so the bytes cannot tell them apart and one type reads them all. Stitches are kept and drawn in the
/// file's own unit of 1/6 mm. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(250)]
[FormatMimeType("application/x-pfaff-pcs")]
public sealed class PfaffPcsFile :
  IImageFormatReader<PfaffPcsFile>, IImageToRawImage<PfaffPcsFile>,
  IImageFromRawImage<PfaffPcsFile>, IImageFormatWriter<PfaffPcsFile> {

  /// <summary>The colour slots every producer writes; also the most threads a file holds here.</summary>
  public const int ColorSlots = 16;

  static string IImageFormatMetadata<PfaffPcsFile>.PrimaryExtension => ".pcs";
  static string[] IImageFormatMetadata<PfaffPcsFile>.FileExtensions => [".pcs", ".pcd", ".pcq"];
  static PfaffPcsFile IImageFormatReader<PfaffPcsFile>.FromSpan(ReadOnlySpan<byte> data) => PfaffPcsReader.FromSpan(data);

  /// <summary>No magic number; the header's structure and the first records' control bytes are checked.</summary>
  static bool? IImageFormatMetadata<PfaffPcsFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => PfaffPcsReader.LooksLikeHeader(header) ? true : null;

  static bool? IImageFormatMetadata<PfaffPcsFile>.MatchesContent(ReadOnlySpan<byte> data)
    => PfaffPcsReader.LooksLikeHeader(data);

  /// <summary>The version byte; <c>'2'</c> in every sample.</summary>
  public byte Version { get; init; } = (byte)'2';

  /// <summary>The hoop byte: 0 PCD, 1 PCQ (Maxi), 2 PCS small hoop, 3 PCS large hoop.</summary>
  public byte Hoop { get; init; } = 3;

  /// <summary>The colour table as stored, unused slots included; pyembroidery's thread list.</summary>
  public IReadOnlyList<int> Palette { get; init; } = [];

  /// <summary>The stitch count the header states.</summary>
  public int StatedStitchCount { get; init; }

  /// <summary>The needle path in 1/6 mm, Y pointing down: pyembroidery's list before its 5/3 scaling.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block: the first slot, then the slot each colour change names.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(PfaffPcsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "PCS");
  }

  /// <summary>Digitizes a picture as DST does, one pixel to one unit, with at most 16 threads.</summary>
  public static PfaffPcsFile FromRawImage(RawImage image) {
    var (stitches, threads) = StitchPicture.Digitize(image, ColorSlots);
    return new PfaffPcsFile { Stitches = stitches, Threads = threads };
  }

  public static byte[] ToBytes(PfaffPcsFile file) => PfaffPcsWriter.ToBytes(file);
}
