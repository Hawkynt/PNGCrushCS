using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>In-memory representation of a Pfaff Creative PCM (Macintosh) embroidery file.</summary>
/// <remarks>
/// PCS's big-endian sibling: the version and hoop bytes, a 16-bit colour count, a 16-bit index per
/// colour into a fixed 16-colour table, a 16-bit stitch count and the nine-byte records with their
/// coordinates big-endian (see <see cref="PfaffRecords"/>). Stitches are kept and drawn in the
/// file's own unit of 1/6 mm. See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(250)]
[FormatMimeType("application/x-pfaff-pcm")]
public sealed class PfaffPcmFile :
  IImageFormatReader<PfaffPcmFile>, IImageToRawImage<PfaffPcmFile>,
  IImageFromRawImage<PfaffPcmFile>, IImageFormatWriter<PfaffPcmFile> {

  /// <summary>
  /// The colours a PCM can name, copied exactly from pyembroidery's <c>PcmReader.py</c> (MIT): the
  /// sixteen colours of the classic Macintosh palette.
  /// </summary>
  public static IReadOnlyList<int> Table { get; } = [
    0x000000, 0x000080, 0x0000FF, 0x008080, 0x00FFFF, 0x800080, 0xFF00FF, 0x800000,
    0xFF0000, 0x008000, 0x00FF00, 0x808000, 0xFFFF00, 0x808080, 0xC0C0C0, 0xFFFFFF,
  ];

  static string IImageFormatMetadata<PfaffPcmFile>.PrimaryExtension => ".pcm";
  static string[] IImageFormatMetadata<PfaffPcmFile>.FileExtensions => [".pcm"];
  static PfaffPcmFile IImageFormatReader<PfaffPcmFile>.FromSpan(ReadOnlySpan<byte> data) => PfaffPcmReader.FromSpan(data);

  static bool? IImageFormatMetadata<PfaffPcmFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => PfaffPcmReader.LooksLikeHeader(header) ? true : null;

  static bool? IImageFormatMetadata<PfaffPcmFile>.MatchesContent(ReadOnlySpan<byte> data)
    => PfaffPcmReader.LooksLikeHeader(data);

  /// <summary>The version byte; <c>'2'</c> in every sample.</summary>
  public byte Version { get; init; } = (byte)'2';

  /// <summary>The hoop byte, as in PCS.</summary>
  public byte Hoop { get; init; } = 3;

  /// <summary>The table index of each colour slot, as stored; pyembroidery's thread list names these.</summary>
  public IReadOnlyList<int> ColorIndices { get; init; } = [];

  /// <summary>The stitch count the header states.</summary>
  public int StatedStitchCount { get; init; }

  /// <summary>The needle path in 1/6 mm, Y pointing down: pyembroidery's list before its 5/3 scaling.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block: the first slot's colour, then the table entry each colour change names.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  public static RawImage ToRawImage(PfaffPcmFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "PCM");
  }

  /// <summary>Digitizes a picture as DST does, one pixel to one unit, then names each thread by its nearest table colour.</summary>
  public static PfaffPcmFile FromRawImage(RawImage image) {
    var (stitches, threads) = StitchPicture.Digitize(image, Table.Count);
    var charted = new DstThread[threads.Count];
    for (var i = 0; i < threads.Count; ++i)
      charted[i] = new DstThread(Table[StitchPicture.Nearest(threads[i].Color, Table)]);
    return new PfaffPcmFile { Stitches = stitches, Threads = charted };
  }

  public static byte[] ToBytes(PfaffPcmFile file) => PfaffPcmWriter.ToBytes(file);
}
