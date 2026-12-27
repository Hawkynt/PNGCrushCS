using System;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.BitsVoltsBro;

/// <summary>In-memory representation of a Bits & Volts BRO embroidery file.</summary>
/// <remarks>
/// The Bits &amp; Volts design file: a 256-byte header that starts with <c>55 01 00</c> and the
/// design name, then two-byte signed stitch moves with <c>0x80</c> escapes for jumps, needle
/// changes and the end.
/// </remarks>
[FormatDetectionPriority(180)]
public sealed class BitsVoltsBroFile : IImageFormatReader<BitsVoltsBroFile>, IImageToRawImage<BitsVoltsBroFile> {

  static string IImageFormatMetadata<BitsVoltsBroFile>.PrimaryExtension => ".bro";
  static string[] IImageFormatMetadata<BitsVoltsBroFile>.FileExtensions => [".bro"];
  static BitsVoltsBroFile IImageFormatReader<BitsVoltsBroFile>.FromSpan(ReadOnlySpan<byte> data) => BitsVoltsBroReader.FromSpan(data);

  /// <summary>The header's first three bytes, <c>55 01 00</c>, are all every BRO shares; too few to claim a file on.</summary>
  static bool? IImageFormatMetadata<BitsVoltsBroFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 3 && (header[0] != 0x55 || header[1] != 0x01 || header[2] != 0x00) ? false : null;

  /// <summary>The needle path and the threads the file names.</summary>
  public EmbroideryPattern Pattern { get; init; } = new();

  public static RawImage ToRawImage(BitsVoltsBroFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryRenderer.ToRawImage(file.Pattern, "Bits & Volts BRO");
  }
}
