using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.U01;

/// <summary>In-memory representation of a Barudan U01 embroidery file.</summary>
/// <remarks>
/// A U01 is a 256-byte header, the first 128 bytes ASCII <c>0</c>, followed by three-byte records:
/// a control byte (bit 7 always set, bits 5 and 6 the signs of X and Y, bits 0-4 the function), the
/// Y distance and the X distance, each at most 127 units of 0.1 mm. Functions select one of fifteen
/// needles rather than naming colours, so the format carries no thread colours and the renderer
/// gives each needle a fixed one. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-barudan-u01")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class U01File :
  IImageFormatReader<U01File>, IImageToRawImage<U01File>,
  IImageFromRawImage<U01File>, IImageFormatWriter<U01File>, IImageInfoReader<U01File> {

  /// <summary>The size of the header in front of the records.</summary>
  public const int HeaderSize = 0x100;

  /// <summary>How many leading header bytes are ASCII <c>0</c>.</summary>
  public const int FillerSize = 0x80;

  /// <summary>The longest move one record can make along either axis.</summary>
  public const int MaximumStep = 127;

  /// <summary>The highest needle a record can select: functions 0x09-0x17 are needles 1-15.</summary>
  public const int MaximumNeedle = 15;

  static string IImageFormatMetadata<U01File>.PrimaryExtension => ".u01";
  static string[] IImageFormatMetadata<U01File>.FileExtensions => [".u01", ".u00", ".u02"];
  static U01File IImageFormatReader<U01File>.FromSpan(ReadOnlySpan<byte> data) => U01Reader.FromSpan(data);

  /// <summary>The header's ASCII-zero filler is the only signature the format has.</summary>
  static bool? IImageFormatMetadata<U01File>.MatchesSignature(ReadOnlySpan<byte> header)
    => U01Reader.HasFiller(header) ? true : null;

  /// <summary>The needle path, as pyembroidery reads it, Y pointing down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The header's leftmost X, as written.</summary>
  public int StatedMinX { get; init; }

  /// <summary>The header's topmost Y, in the format's own upward sense: minus the largest downward Y.</summary>
  public int StatedMinY { get; init; }

  /// <summary>The header's rightmost X.</summary>
  public int StatedMaxX { get; init; }

  /// <summary>The header's bottom Y, upward: minus the least downward Y.</summary>
  public int StatedMaxY { get; init; }

  /// <summary>The header's record count: the records, the end record included, plus one.</summary>
  public int StatedRecordCount { get; init; }

  /// <summary>The header's X of the last point.</summary>
  public int StatedEndX { get; init; }

  /// <summary>The header's Y of the last point, upward.</summary>
  public int StatedEndY { get; init; }

  /// <summary>Reads the canvas size by decoding the records, which is cheap and exact; the header extents are not.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!U01Reader.HasFiller(header) || header.Length < HeaderSize)
      return null;

    try {
      var stitches = U01Reader.ReadRecords(header[HeaderSize..], out _);
      if (!EmbroideryCanvas.Sews(stitches))
        return null;

      var (minX, minY, maxX, maxY) = EmbroideryCanvas.Frame(stitches);
      return new((int)Math.Min(int.MaxValue, (long)maxX - minX + 1), (int)Math.Min(int.MaxValue, (long)maxY - minY + 1), 24, "Rgb24", "None");
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(U01File file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, [], "U01", EmbroideryRendering.PyEmbroideryEncoder);
  }

  /// <summary>Digitizes a picture: up to fifteen colours, one needle each, nearest-thread folding beyond.</summary>
  /// <remarks>The format stores needles, not colours, so what comes back is the picture's shapes in the needle palette.</remarks>
  public static U01File FromRawImage(RawImage image) {
    var (stitches, _) = EmbroideryDigitizer.ToNeedlePath(image, MaximumNeedle, short.MaxValue, EmbroideryThreadChange.NeedleSet, "U01");
    return new() { Stitches = stitches };
  }

  public static byte[] ToBytes(U01File file) => U01Writer.ToBytes(file);
}
