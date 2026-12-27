using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.EmbroideryDat;

/// <summary>In-memory representation of a Barudan or Sunstar DAT embroidery file.</summary>
/// <remarks>
/// <c>.dat</c> is a name many unrelated formats use, and neither machine's layout has a magic
/// number, so a file is taken for one only when its records parse from start to end record. See
/// <c>SPEC.md</c> beside this file. Neither variant names thread colours; the renderer uses a fixed
/// palette, needle by needle for Barudan and block by block for Sunstar.
/// </remarks>
[FormatDetectionPriority(950)]
[FormatMimeType("application/x-embroidery-dat")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class EmbroideryDatFile :
  IImageFormatReader<EmbroideryDatFile>, IImageToRawImage<EmbroideryDatFile>, IImageInfoReader<EmbroideryDatFile> {

  /// <summary>The size of the Sunstar header in front of its records.</summary>
  public const int SunstarHeaderSize = 0x100;

  static string IImageFormatMetadata<EmbroideryDatFile>.PrimaryExtension => ".dat";
  static string[] IImageFormatMetadata<EmbroideryDatFile>.FileExtensions => [".dat"];
  static EmbroideryDatFile IImageFormatReader<EmbroideryDatFile>.FromSpan(ReadOnlySpan<byte> data) => EmbroideryDatReader.FromSpan(data);

  static bool? IImageFormatMetadata<EmbroideryDatFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => EmbroideryDatReader.Recognises(header) ? true : null;

  /// <summary>Which layout the file uses.</summary>
  public EmbroideryDatVariant Variant { get; init; }

  /// <summary>The needle path, as pyembroidery reads it, Y pointing down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!EmbroideryDatReader.TryRead(header, out var file, out _))
      return null;

    var (minX, minY, maxX, maxY) = EmbroideryCanvas.Frame(file!.Stitches);
    return new((int)Math.Min(int.MaxValue, (long)maxX - minX + 1), (int)Math.Min(int.MaxValue, (long)maxY - minY + 1), 24, "Rgb24", "None");
  }

  public static RawImage ToRawImage(EmbroideryDatFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, [], "DAT", EmbroideryRendering.PyEmbroideryEncoder);
  }
}
