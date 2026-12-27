using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Phb;

/// <summary>In-memory representation of a Brother PHB embroidery file.</summary>
/// <remarks>
/// <c>#PHB</c>, a version, a PES-like header with the thread list at 0x71 and a chain of section
/// lengths that leads to an embedded PEC stitch block, decoded by the PES package's PEC reader.
/// Read-only: no writer exists anywhere to check one against. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x23, 0x50, 0x48, 0x42])]
[FormatMimeType("application/x-phb")]
public sealed class PhbFile : IImageFormatReader<PhbFile>, IImageToRawImage<PhbFile> {

  static string IImageFormatMetadata<PhbFile>.PrimaryExtension => ".phb";
  static string[] IImageFormatMetadata<PhbFile>.FileExtensions => [".phb"];
  static PhbFile IImageFormatReader<PhbFile>.FromSpan(ReadOnlySpan<byte> data) => PhbReader.FromSpan(data);

  /// <summary>The four version characters after <c>#PHB</c>.</summary>
  public string Version { get; init; } = string.Empty;

  /// <summary>The needle path, as pyembroidery reads it: Y pointing down, an end entry last.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>One Brother chart thread per colour block, the chart index as catalogue number.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(PhbFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "PHB");
  }
}
