using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Pec;

/// <summary>In-memory representation of a stand-alone Brother PEC embroidery file.</summary>
/// <remarks>
/// The PEC section of a PES on its own behind <c>#PEC0001</c>: a label, one Brother chart index per
/// colour block, a delta-coded stitch stream and 48x38 monochrome icons. Reading draws the needle
/// path; writing digitizes pixels the way the PES writer does. See SPEC.md beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMimeType("application/x-pec")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed record PecFile :
  IImageFormatReader<PecFile>, IImageToRawImage<PecFile>, IImageFromRawImage<PecFile>,
  IImageFormatWriter<PecFile>, IImageInfoReader<PecFile>, IMultiImageFileFormat<PecFile> {

  /// <summary>The eight bytes a stand-alone PEC starts with.</summary>
  public static ReadOnlySpan<byte> Signature => "#PEC0001"u8;

  static string IImageFormatMetadata<PecFile>.PrimaryExtension => ".pec";
  static string[] IImageFormatMetadata<PecFile>.FileExtensions => [".pec"];
  static PecFile IImageFormatReader<PecFile>.FromSpan(ReadOnlySpan<byte> data) => PecReader.FromSpan(data);

  static bool? IImageFormatMetadata<PecFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..8].SequenceEqual(Signature) ? true : null;

  /// <summary>The <c>LA:</c> field, at most 16 characters.</summary>
  public string Label { get; init; } = "Untitled";

  /// <summary>The needle path, as pyembroidery reads it.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block, repeated threads behind a stop removed.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  /// <summary>The chart index of every block as stored, stops included; empty to derive them from <see cref="Threads"/>.</summary>
  public IReadOnlyList<byte> ColorIndices { get; init; } = [];

  /// <summary>The icons, design first, then one per block; empty to draw them when writing.</summary>
  public IReadOnlyList<byte[]> Icons { get; init; } = [];

  /// <summary>Bytes per icon row.</summary>
  public int IconStride { get; init; } = PecSection.IconStride;

  /// <summary>Icon rows.</summary>
  public int IconHeight { get; init; } = PecSection.IconHeight;

  /// <summary>The design width the stitch header stated.</summary>
  public int StatedWidth { get; init; }

  /// <summary>The design height the stitch header stated.</summary>
  public int StatedHeight { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    // The stated extents leave out the start point the drawing includes, so the frame is measured
    // from the stitches, which follow the header closely.
    try {
      var file = PecReader.FromSpan(header);
      var (width, height) = EmbroideryCanvas.Size(file.Stitches);
      return new(width, height, 24, "Rgb24", "None", ImageCount(file));
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(PecFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "PEC");
  }

  public static int ImageCount(PecFile file) => 1 + file.Icons.Count;

  public static RawImage ToRawImage(PecFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index == 0)
      return ToRawImage(file);
    if ((uint)(index - 1) >= (uint)file.Icons.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var icon = file.Icons[index - 1];
    var width = file.IconStride * 8;
    var height = file.IconHeight;
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var set = (icon[y * file.IconStride + x / 8] >> (x % 8) & 1) != 0;
      pixels.AsSpan((y * width + x) * 3, 3).Fill(set ? (byte)0 : (byte)0xFF);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  public static PecFile FromRawImage(RawImage image) {
    var plan = EmbroideryDigitizer.Digitize(image, "PEC", ushort.MaxValue + 1, 0, PecWriter.NamedChart, PecSection.MaximumBlocks);
    var threads = new EmbroideryThread[plan.Blocks.Count];
    var indices = new byte[plan.Blocks.Count];
    for (var i = 0; i < threads.Length; ++i) {
      indices[i] = (byte)(plan.Blocks[i].ChartIndex + 1);
      threads[i] = PecReader.ChartThread(indices[i]);
    }

    return new() { Stitches = plan.ToStitches(), Threads = threads, ColorIndices = indices };
  }

  public static byte[] ToBytes(PecFile file) => PecWriter.ToBytes(file);
}
