using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.HappyTap;

/// <summary>In-memory representation of a Happy TAP embroidery file.</summary>
/// <remarks>
/// Happy's design file is Tajima DST's stitch records without DST's 512-byte header, and so without
/// a name or thread colours. The extension is shared with Oric tape images; a TAP is recognised by
/// its records running to an end record at the end of the file.
/// <para/>
/// Writing digitizes a raster the way the DST writer does and writes its records. It claims no
/// oracle in the registry: a TAP carries no colours, so a rendering compared with pyembroidery's
/// measures two fallback palettes rather than the file. The stitch list pyembroidery reads from what
/// it writes is compared entry for entry in the tests instead.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class HappyTapFile :
  IImageFormatReader<HappyTapFile>, IImageToRawImage<HappyTapFile>,
  IImageFromRawImage<HappyTapFile>, IImageFormatWriter<HappyTapFile> {

  static string IImageFormatMetadata<HappyTapFile>.PrimaryExtension => ".tap";
  static string[] IImageFormatMetadata<HappyTapFile>.FileExtensions => [".tap"];
  static HappyTapFile IImageFormatReader<HappyTapFile>.FromSpan(ReadOnlySpan<byte> data) => HappyTapReader.FromSpan(data);

  /// <summary>Whether the whole file is DST records ending in an end record.</summary>
  static bool? IImageFormatMetadata<HappyTapFile>.MatchesContent(ReadOnlySpan<byte> data)
    => HappyTapReader.LooksLikeRecords(data);

  /// <summary>The needle path. A TAP names no threads.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(HappyTapFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Happy TAP");
  }

  public static HappyTapFile FromRawImage(RawImage image) => new() { Pattern = EmbroideryDigitizer.FromRawImage(image, needles: false) };

  public static byte[] ToBytes(HappyTapFile file) => HappyTapWriter.ToBytes(file);
}
