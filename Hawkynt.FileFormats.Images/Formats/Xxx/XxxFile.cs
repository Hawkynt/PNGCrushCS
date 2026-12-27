using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Xxx;

/// <summary>In-memory representation of a Singer / Compucon XXX embroidery file.</summary>
/// <remarks>
/// A 256-byte header (stitch count at 0x17, thread count at 0x27, extents, the offset of the stitch
/// end at 0xFC), two signed bytes per stitch with <c>0x7F</c> escaping jumps, trims, colour changes
/// and the end, <c>0x7D</c> introducing a 16-bit move, and after the end an RGB palette. See
/// <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(960)]
[FormatMimeType("application/x-singer-xxx")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class XxxFile :
  IImageFormatReader<XxxFile>, IImageToRawImage<XxxFile>,
  IImageFromRawImage<XxxFile>, IImageFormatWriter<XxxFile>, IImageInfoReader<XxxFile> {

  /// <summary>The size of the header in front of the stitches.</summary>
  public const int HeaderSize = 0x100;

  /// <summary>The longest move one stitch record makes along either axis, as pyembroidery's writer allows.</summary>
  public const int MaximumStep = 123;

  /// <summary>How many palette entries pyembroidery's writer reserves room for, and so how many the digitizer keeps.</summary>
  public const int PaletteSize = 21;

  static string IImageFormatMetadata<XxxFile>.PrimaryExtension => ".xxx";
  static string[] IImageFormatMetadata<XxxFile>.FileExtensions => [".xxx"];
  static XxxFile IImageFormatReader<XxxFile>.FromSpan(ReadOnlySpan<byte> data) => XxxReader.FromSpan(data);

  static bool? IImageFormatMetadata<XxxFile>.MatchesSignature(ReadOnlySpan<byte> header) => XxxReader.Recognises(header);

  /// <summary>The needle path, as pyembroidery reads it, Y pointing down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The palette after the stitches, in colour-change order.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  /// <summary>The header's stitch count at 0x17, as written.</summary>
  public int StatedStitchCount { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    XxxFile file;
    try {
      file = XxxReader.FromSpan(header);
    } catch (System.IO.InvalidDataException) {
      return null;
    }

    var (minX, minY, maxX, maxY) = EmbroideryCanvas.Frame(file.Stitches);
    return new((int)Math.Min(int.MaxValue, (long)maxX - minX + 1), (int)Math.Min(int.MaxValue, (long)maxY - minY + 1), 24, "Rgb24", "None");
  }

  public static RawImage ToRawImage(XxxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "XXX", EmbroideryRendering.PyEmbroideryEncoder);
  }

  /// <summary>Digitizes a picture; up to <see cref="PaletteSize"/> colours are kept exactly.</summary>
  public static XxxFile FromRawImage(RawImage image) {
    var (stitches, threads) = EmbroideryDigitizer.ToNeedlePath(image, PaletteSize, short.MaxValue, EmbroideryThreadChange.ColorChange, "XXX");
    return new() { Stitches = stitches, Threads = threads };
  }

  public static byte[] ToBytes(XxxFile file) => XxxWriter.ToBytes(file);
}
