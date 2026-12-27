using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Vp4;

/// <summary>The hoop a VP4 design was laid out for.</summary>
/// <param name="Name">The hoop's name, such as <c>UniSquare2</c>.</param>
/// <param name="Family">The machine or hoop family, such as <c>Universal</c>.</param>
/// <param name="Width">Width in 0.1 mm.</param>
/// <param name="Height">Height in 0.1 mm.</param>
public sealed record Vp4Hoop(string Name, string Family, int Width, int Height);

/// <summary>In-memory representation of a Husqvarna Viking / Pfaff VP4 (Premier+ 2) embroidery file.</summary>
/// <remarks>
/// Little-endian tagged chunks: file information, hoop, the artwork as PNG, then designs of colour
/// blocks whose stitch bytes are VP3's. Read only; see SPEC.md beside this file.
/// </remarks>
[FormatDetectionPriority(181)]
[FormatMimeType("application/x-vp4")]
public sealed record Vp4File : IImageFormatReader<Vp4File>, IImageToRawImage<Vp4File>, IImageInfoReader<Vp4File> {

  /// <summary>The five bytes a VP4 starts with.</summary>
  public static ReadOnlySpan<byte> Signature => "%Vp4%"u8;

  static string IImageFormatMetadata<Vp4File>.PrimaryExtension => ".vp4";
  static string[] IImageFormatMetadata<Vp4File>.FileExtensions => [".vp4"];
  static Vp4File IImageFormatReader<Vp4File>.FromSpan(ReadOnlySpan<byte> data) => Vp4Reader.FromSpan(data);

  static bool? IImageFormatMetadata<Vp4File>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..5].SequenceEqual(Signature) ? true : null;

  /// <summary>The needle path in 0.1 mm, Y down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  /// <summary>The message of every stop, in order; empty where the stop has none.</summary>
  public IReadOnlyList<string> StopMessages { get; init; } = [];

  /// <summary>The hoop, or null where the file names none.</summary>
  public Vp4Hoop? Hoop { get; init; }

  /// <summary>The artwork the design was digitised from, as the PNG stored, or null.</summary>
  public byte[]? Background { get; init; }

  /// <summary>The stitch count the file states.</summary>
  public int StatedStitchCount { get; init; }

  /// <summary>The extents the file states in 0.1 mm: min x, min y, max x, max y.</summary>
  public (int MinX, int MinY, int MaxX, int MaxY) StatedExtents { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = EmbroideryCanvas.Size(Vp4Reader.FromSpan(header).Stitches);
      return new(width, height, 24, "Rgb24", "None");
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(Vp4File file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "VP4");
  }
}
