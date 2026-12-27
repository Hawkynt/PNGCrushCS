using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Shv;

/// <summary>In-memory representation of a Husqvarna Viking Designer I SHV embroidery file.</summary>
/// <remarks>
/// An 86-byte text banner, the design name, a small preview bitmap, a colour table giving each
/// thread's chart number and stitch count, then two-byte stitch records, big-endian where wider.
/// Read-only: no writer exists anywhere to check one against, and the bytes pyembroidery skips in
/// the header and colour table are not understood. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(190)]
[FormatMimeType("application/x-shv")]
public sealed class ShvFile : IImageFormatReader<ShvFile>, IImageToRawImage<ShvFile> {

  /// <summary>The length of the text banner every SHV starts with.</summary>
  public const int BannerLength = 0x56;

  /// <summary>The openings of every banner seen: Viking's own, Wings' eXPerience and Wilcom's.</summary>
  internal static readonly string[] BannerOpenings = [
    "Embroidery disk created using software licensed from Viking",
    "This Design was created with the Wings",
    "This is an SHV format embroidery file",
  ];

  static string IImageFormatMetadata<ShvFile>.PrimaryExtension => ".shv";
  static string[] IImageFormatMetadata<ShvFile>.FileExtensions => [".shv"];
  static ShvFile IImageFormatReader<ShvFile>.FromSpan(ReadOnlySpan<byte> data) => ShvReader.FromSpan(data);

  /// <summary>An SHV has no magic number; its banner is printable text that opens with one of the known sentences.</summary>
  static bool? IImageFormatMetadata<ShvFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => ShvReader.LooksLikeBanner(header) ? true : null;

  /// <summary>The banner text, as stored.</summary>
  public string Banner { get; init; } = string.Empty;

  /// <summary>The design name after the banner.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>The preview's width in bytes and its height in rows, as the header states them.</summary>
  public (int Width, int Height) PreviewSize { get; init; }

  /// <summary>The stitch count the colour table states for each thread, in order.</summary>
  public IReadOnlyList<long> StitchesPerThread { get; init; } = [];

  /// <summary>The needle path, as pyembroidery reads it: an end entry last.</summary>
  /// <remarks>SHV stores Y pointing down already; pyembroidery does not flip it and neither does this.</remarks>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>One thread per colour of the table, from the SHV chart.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(ShvFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "SHV");
  }
}
