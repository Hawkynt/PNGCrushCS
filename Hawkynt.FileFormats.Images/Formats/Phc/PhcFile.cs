using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Phc;

/// <summary>In-memory representation of a Brother PHC embroidery file.</summary>
/// <remarks>
/// <c>#PHC</c>, a version, a header with the thread list at 0x4D, the PEC preview icons, and section
/// lengths that lead to an embedded PEC stitch block, decoded by the PES package's PEC reader.
/// Read-only: no writer exists anywhere to check one against. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x23, 0x50, 0x48, 0x43])]
[FormatMimeType("application/x-phc")]
public sealed class PhcFile : IImageFormatReader<PhcFile>, IImageToRawImage<PhcFile> {

  static string IImageFormatMetadata<PhcFile>.PrimaryExtension => ".phc";
  static string[] IImageFormatMetadata<PhcFile>.FileExtensions => [".phc"];
  static PhcFile IImageFormatReader<PhcFile>.FromSpan(ReadOnlySpan<byte> data) => PhcReader.FromSpan(data);

  /// <summary>The four version characters after <c>#PHC</c>.</summary>
  public string Version { get; init; } = string.Empty;

  /// <summary>The needle path, as pyembroidery reads it: Y pointing down, an end entry last.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>One Brother chart thread per colour block, the chart index as catalogue number.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(PhcFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "PHC");
  }
}
