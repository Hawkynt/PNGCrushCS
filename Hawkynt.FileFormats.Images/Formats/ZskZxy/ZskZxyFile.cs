using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZskZxy;

/// <summary>In-memory representation of a ZSK ZXY embroidery file.</summary>
/// <remarks>
/// ZSK's ZXY design file (usually <c>.z00</c>, <c>.z01</c> or <c>.z02</c>): a chain of blocks,
/// each <c>0xF0</c>, a big-endian 16-bit length and that many bytes, then three-byte records of a
/// control byte and X and Y magnitudes. The first block is the 458-byte header with the design
/// name; the thread blocks after it, where a writer adds them, give each needle's colour.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class ZskZxyFile : IImageFormatReader<ZskZxyFile>, IImageToRawImage<ZskZxyFile> {

  static string IImageFormatMetadata<ZskZxyFile>.PrimaryExtension => ".zxy";
  static string[] IImageFormatMetadata<ZskZxyFile>.FileExtensions => [".zxy", ".z00", ".z01", ".z02"];
  static ZskZxyFile IImageFormatReader<ZskZxyFile>.FromSpan(ReadOnlySpan<byte> data) => ZskZxyReader.FromSpan(data);

  /// <summary>The first block is <c>F0 01 CA</c> followed by <c>00 01</c> in every file seen.</summary>
  static bool? IImageFormatMetadata<ZskZxyFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[0] == 0xF0 && header[1] == 0x01 && header[2] == 0xCA && header[3] == 0x00 && header[4] == 0x01 ? true : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(ZskZxyFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "ZSK ZXY");
  }
}
