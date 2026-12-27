using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Jef;

/// <summary>In-memory representation of a Janome JEF embroidery file.</summary>
/// <remarks>
/// A 116-byte header with date, counts, hoop and extents, Janome chart indices per colour block,
/// then two-byte stitch records with <c>0x80</c> escapes. See SPEC.md beside this file.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-jef")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed record JefFile :
  IImageFormatReader<JefFile>, IImageToRawImage<JefFile>, IImageFromRawImage<JefFile>,
  IImageFormatWriter<JefFile>, IImageInfoReader<JefFile> {

  /// <summary>The fixed part of the header, up to the colour table.</summary>
  public const int HeaderSize = 0x74;

  static string IImageFormatMetadata<JefFile>.PrimaryExtension => ".jef";
  static string[] IImageFormatMetadata<JefFile>.FileExtensions => [".jef"];
  static JefFile IImageFormatReader<JefFile>.FromSpan(ReadOnlySpan<byte> data) => JefReader.FromSpan(data);

  static bool? IImageFormatMetadata<JefFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => JefReader.LooksLikeHeader(header) ? true : null;

  /// <summary>The needle path, as pyembroidery reads it.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block; null where the chart entry names none.</summary>
  public IReadOnlyList<EmbroideryThread?> Threads { get; init; } = [];

  /// <summary>The chart index of every block as stored; empty to derive them from <see cref="Threads"/>.</summary>
  public IReadOnlyList<int> ColorIndices { get; init; } = [];

  /// <summary>The thread type of every block as stored; empty for 0x0D throughout.</summary>
  public IReadOnlyList<int> ThreadTypes { get; init; } = [];

  /// <summary>The header flags word.</summary>
  public int Flags { get; init; } = 0x14;

  /// <summary>The date field, <c>yyyyMMddHHmmss</c>, or null for the writer's default.</summary>
  public string? Date { get; init; }

  /// <summary>The hoop code, or null to choose it from the design size.</summary>
  public int? HoopCode { get; init; }

  /// <summary>Left, top, right, bottom distances of the design from its centre, or null to measure them.</summary>
  public IReadOnlyList<int>? Extents { get; init; }

  /// <summary>Sixteen hoop edge distances, four per hoop, or null to compute them.</summary>
  public IReadOnlyList<int>? HoopEdges { get; init; }

  /// <summary>What the header said the point count was.</summary>
  public int StatedPointCount { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = EmbroideryCanvas.Size(JefReader.FromSpan(header).Stitches);
      return new(width, height, 24, "Rgb24", "None");
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(JefFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "JEF");
  }

  public static JefFile FromRawImage(RawImage image) {
    var plan = EmbroideryDigitizer.Digitize(image, "JEF", 10_000, 0, JefThreadChart.Colors[1..], int.MaxValue);
    var threads = new EmbroideryThread?[plan.Blocks.Count];
    var indices = new int[plan.Blocks.Count];
    for (var i = 0; i < threads.Length; ++i) {
      indices[i] = plan.Blocks[i].ChartIndex + 1;
      threads[i] = JefReader.ChartThread(indices[i]);
    }

    return new() { Stitches = plan.ToStitches(), Threads = threads, ColorIndices = indices };
  }

  public static byte[] ToBytes(JefFile file) => JefWriter.ToBytes(file);
}
