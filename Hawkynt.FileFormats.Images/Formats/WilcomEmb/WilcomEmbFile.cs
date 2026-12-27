using System;
using FileFormat.Core;

namespace FileFormat.WilcomEmb;

/// <summary>The previews in a Wilcom EmbroideryStudio (ES) EMB design.</summary>
/// <remarks>
/// An EMB is an OLE compound file. Its design itself, the <c>DesignDocument</c> stream, is
/// encrypted, and no open description or implementation of it is known, so its stitches are not
/// read. What is readable are the two previews Wilcom stores beside it, each a stream holding a
/// 32-bit little-endian length and a zlib stream of that many bytes: <c>TRUEVIEW_ICON</c>, a JPEG
/// rendering of the design as sewn (256×256 in the samples), and <c>DESIGN_ICON</c>, a 100×100
/// 8-bit BMP. The picture is the TrueView rendering where there is one, the design icon otherwise.
/// </remarks>
[FormatDetectionPriority(99)]
public sealed class WilcomEmbFile : IImageFormatReader<WilcomEmbFile>, IImageToRawImage<WilcomEmbFile> {

  static string IImageFormatMetadata<WilcomEmbFile>.PrimaryExtension => ".emb";
  static string[] IImageFormatMetadata<WilcomEmbFile>.FileExtensions => [".emb"];
  static WilcomEmbFile IImageFormatReader<WilcomEmbFile>.FromSpan(ReadOnlySpan<byte> data) => WilcomEmbReader.FromSpan(data);

  /// <summary>
  /// An EMB opens with the compound-file signature, which many formats share; shown the whole file,
  /// its Wilcom streams tell it apart. Asked before FlashPix, which takes any compound file.
  /// </summary>
  static bool? IImageFormatMetadata<WilcomEmbFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 8)
      return null;
    if (!header[..8].SequenceEqual(WilcomEmbReader.CompoundFileSignature))
      return false;

    return WilcomEmbReader.HasWilcomStreams(header) ? true : null;
  }

  /// <summary>The <c>TRUEVIEW_ICON</c> rendering, or null where the file has none or it does not decode.</summary>
  public RawImage? TrueView { get; init; }

  /// <summary>The <c>DESIGN_ICON</c> picture, or null where the file has none or it does not decode.</summary>
  public RawImage? DesignIcon { get; init; }

  /// <summary>The inflated <c>TRUEVIEW_ICON</c> stream, a JPEG, or null where there is none.</summary>
  public byte[]? TrueViewJpeg { get; init; }

  /// <summary>The inflated <c>DESIGN_ICON</c> stream, a BMP, or null where there is none.</summary>
  public byte[]? DesignIconBmp { get; init; }

  /// <summary>The names of the compound file's streams, as paths from its root.</summary>
  public System.Collections.Generic.IReadOnlyList<string> StreamNames { get; init; } = [];

  public static RawImage ToRawImage(WilcomEmbFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.TrueView ?? file.DesignIcon
      ?? throw new ArgumentException("Wilcom EMB file carries no readable preview.", nameof(file));
  }
}
