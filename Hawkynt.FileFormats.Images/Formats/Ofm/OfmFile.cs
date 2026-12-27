using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Fpx;

namespace FileFormat.Ofm;

/// <summary>In-memory representation of a Melco DesignShop OFM (pre-v11) design.</summary>
/// <remarks>
/// An OFM before DesignShop 11 is a compound file. Its <c>EdsIV Object</c> stream is an MFC archive
/// of digitizing objects (walks, columns, fills, manual stitches) from which DesignShop's engine
/// generates the stitches; the only public sample holds no expanded stitches, so no stitch list is
/// read. What is read is the <c>Design Icon</c> stream, the preview DesignShop shows: a 32-bit
/// prefix and a Windows bitmap. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(90)]
[FormatMimeType("application/x-melco-ofm")]
[VerifiedBy(ConformanceOracle.None)]
public sealed class OfmFile :
  IImageFormatReader<OfmFile>, IImageToRawImage<OfmFile>, IImageInfoReader<OfmFile> {

  /// <summary>The stream that makes a compound file a DesignShop design.</summary>
  public const string ObjectStreamName = "EdsIV Object";

  /// <summary>The stream holding the preview bitmap.</summary>
  public const string IconStreamName = "Design Icon";

  static string IImageFormatMetadata<OfmFile>.PrimaryExtension => ".ofm";
  static string[] IImageFormatMetadata<OfmFile>.FileExtensions => [".ofm"];
  static OfmFile IImageFormatReader<OfmFile>.FromSpan(ReadOnlySpan<byte> data) => OfmReader.FromSpan(data);

  /// <summary>Any compound file may be one; only one with an <c>EdsIV Object</c> stream is.</summary>
  static bool? IImageFormatMetadata<OfmFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => !CompoundFile.HasSignature(header) ? false : OfmReader.HasObjectStream(header);

  /// <summary>The preview bitmap from the <c>Design Icon</c> stream.</summary>
  public required RawImage Icon { get; init; }

  /// <summary>The 32-bit value in front of the bitmap; 4 in the sample.</summary>
  public uint IconPrefix { get; init; }

  /// <summary>The MFC class names the object archive declares, in order: what the design is made of.</summary>
  public IReadOnlyList<string> ObjectClasses { get; init; } = [];

  /// <summary>Every stream in the container, by path.</summary>
  public IReadOnlyList<string> StreamNames { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var icon = OfmReader.FromSpan(header).Icon;
      return new(icon.Width, icon.Height, 24, "Rgb24", "None");
    } catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException) {
      return null;
    }
  }

  public static RawImage ToRawImage(OfmFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Icon;
  }
}
