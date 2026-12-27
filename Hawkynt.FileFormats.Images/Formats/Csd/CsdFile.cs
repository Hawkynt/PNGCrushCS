using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Csd;

/// <summary>In-memory representation of a Singer / Husqvarna CSD (POEM, Huskygram) embroidery file.</summary>
/// <remarks>
/// Every byte after the first eight is encrypted: XORed with one pseudo-random mask and then lowered
/// by another, both generated from a seed by a linear congruential generator. Decrypted, the file is
/// a 16-entry RGB palette, two unknown bytes, a 14-entry colour order and three-byte stitch records.
/// Read-only: no writer exists to check one against and the identifier bytes are not understood.
/// See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x7C, 0x4B, 0xC3, 0x74])]
[FormatMimeType("application/x-csd")]
public sealed class CsdFile : IImageFormatReader<CsdFile>, IImageToRawImage<CsdFile> {

  static string IImageFormatMetadata<CsdFile>.PrimaryExtension => ".csd";
  static string[] IImageFormatMetadata<CsdFile>.FileExtensions => [".csd"];
  static CsdFile IImageFormatReader<CsdFile>.FromSpan(ReadOnlySpan<byte> data) => CsdReader.FromSpan(data);

  /// <summary>The eight plain identifier bytes the file starts with.</summary>
  public byte[] Identifier { get; init; } = [];

  /// <summary>The 16 palette colours, packed 0xRRGGBB.</summary>
  public IReadOnlyList<int> Palette { get; init; } = [];

  /// <summary>The two bytes between the palette and the colour order, decrypted; 127 and 127 in every sample.</summary>
  public (byte First, byte Second) Unknown { get; init; }

  /// <summary>The palette entry each colour block uses, in block order.</summary>
  public IReadOnlyList<byte> ColorOrder { get; init; } = [];

  /// <summary>The needle path: Y pointing down, an end entry last.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>One thread per colour block: the palette entry the colour order names for it.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(CsdFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "CSD");
  }
}
