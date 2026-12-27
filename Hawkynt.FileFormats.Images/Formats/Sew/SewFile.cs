using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Sew;

/// <summary>In-memory representation of a Janome SEW embroidery file.</summary>
/// <remarks>
/// A SEW opens with a thread count and that many indices into the Janome chart; the stitches start
/// at the fixed offset 0x1D78, as two signed bytes each, with <c>0x80</c> escaping a colour change,
/// a jump or a stitch. What lies between the colour table and the stitches is not described
/// anywhere public (it differs between every program that wrote the samples), so the format is
/// read only. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(950)]
[FormatMimeType("application/x-janome-sew")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class SewFile :
  IImageFormatReader<SewFile>, IImageToRawImage<SewFile>, IImageInfoReader<SewFile> {

  /// <summary>Where the stitch records start.</summary>
  public const int StitchOffset = 0x1D78;

  static string IImageFormatMetadata<SewFile>.PrimaryExtension => ".sew";
  static string[] IImageFormatMetadata<SewFile>.FileExtensions => [".sew"];
  static SewFile IImageFormatReader<SewFile>.FromSpan(ReadOnlySpan<byte> data) => SewReader.FromSpan(data);

  static bool? IImageFormatMetadata<SewFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => SewReader.Recognises(header) ? true : null;

  /// <summary>The needle path, as pyembroidery reads it, Y pointing down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The header's chart indices, as stored.</summary>
  public IReadOnlyList<int> ThreadIndices { get; init; } = [];

  /// <summary>The threads the indices name, in colour-change order.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    SewFile file;
    try {
      file = SewReader.FromSpan(header);
    } catch (System.IO.InvalidDataException) {
      return null;
    }

    var (minX, minY, maxX, maxY) = EmbroideryCanvas.Frame(file.Stitches);
    return new((int)Math.Min(int.MaxValue, (long)maxX - minX + 1), (int)Math.Min(int.MaxValue, (long)maxY - minY + 1), 24, "Rgb24", "None");
  }

  public static RawImage ToRawImage(SewFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "SEW", EmbroideryRendering.PyEmbroideryEncoder);
  }
}
