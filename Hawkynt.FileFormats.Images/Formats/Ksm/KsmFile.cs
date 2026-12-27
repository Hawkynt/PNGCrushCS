using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Ksm;

/// <summary>In-memory representation of a Pfaff KSM embroidery file.</summary>
/// <remarks>
/// A 512-byte header (spaces or zeros in every sample) and three-byte records: a Y and an X magnitude
/// and a control byte whose bits 0x40 and 0x20 negate X and Y and whose low five bits are the
/// command. KSM names no colours; needle changes say which needle sews next. Read-only: the only
/// other writer, libembroidery's, writes a two-byte record its own reader and pyembroidery's do not
/// read, and the header and the control byte's high bits are not understood. See <c>SPEC.md</c>.
/// </remarks>
[FormatDetectionPriority(260)]
[FormatMimeType("application/x-ksm")]
public sealed class KsmFile : IImageFormatReader<KsmFile>, IImageToRawImage<KsmFile> {

  /// <summary>The header in front of the records.</summary>
  public const int HeaderSize = 0x200;

  static string IImageFormatMetadata<KsmFile>.PrimaryExtension => ".ksm";
  static string[] IImageFormatMetadata<KsmFile>.FileExtensions => [".ksm"];
  static KsmFile IImageFormatReader<KsmFile>.FromSpan(ReadOnlySpan<byte> data) => KsmReader.FromSpan(data);

  /// <summary>
  /// No magic number: a header of spaces and zeros is the only signature there is. It is claimed by
  /// content only when it opens with a space and at least 64 bytes are blank, since countless files
  /// start with zeros.
  /// </summary>
  static bool? IImageFormatMetadata<KsmFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 64 && header[0] == 0x20 && KsmReader.IsBlank(header[..Math.Min(header.Length, HeaderSize)])
       && (header.Length < HeaderSize + 3 || KsmReader.LooksLikeHeader(header))
      ? true
      : null;

  /// <summary>The needle path, as pyembroidery reads it: Y pointing down, an end entry last.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>The needle each <see cref="DstCommand.NeedleSet"/> entry selects, in order, counted from 1.</summary>
  public IReadOnlyList<int> Needles { get; init; } = [];

  /// <summary>KSM names no colours: every thread is drawn from the fallback palette.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(KsmFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "KSM");
  }
}
