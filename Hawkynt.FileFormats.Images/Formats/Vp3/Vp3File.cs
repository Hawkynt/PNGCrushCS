using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Vp3;

/// <summary>One colour of a VP3 thread record.</summary>
/// <param name="Color">0xRRGGBB.</param>
/// <param name="Parts">The parts byte.</param>
/// <param name="Length">The colour length.</param>
public readonly record struct Vp3ThreadColor(int Color, byte Parts, ushort Length);

/// <summary>What a VP3 thread record says beyond <see cref="EmbroideryThread"/>.</summary>
/// <param name="Transition">The transition byte.</param>
/// <param name="Colors">Every colour of the thread; the last is the thread's colour.</param>
/// <param name="Type">The thread type byte.</param>
/// <param name="Weight">The weight byte (0x28: 40).</param>
public sealed record Vp3ThreadDetail(byte Transition, IReadOnlyList<Vp3ThreadColor> Colors, byte Type, byte Weight);

/// <summary>In-memory representation of a Husqvarna Viking / Pfaff VP3 embroidery file.</summary>
/// <remarks>
/// Big-endian nested blocks: a file block, one design block, one block per colour with its thread
/// and its stitch bytes. See SPEC.md beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMimeType("application/x-vp3")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed record Vp3File :
  IImageFormatReader<Vp3File>, IImageToRawImage<Vp3File>, IImageFromRawImage<Vp3File>,
  IImageFormatWriter<Vp3File>, IImageInfoReader<Vp3File> {

  /// <summary>The six bytes a VP3 starts with.</summary>
  public static ReadOnlySpan<byte> Signature => "%vsm%\0"u8;

  /// <summary>The producer string pyembroidery and most writers put in.</summary>
  public const string DefaultProducer = "Produced by     Software Ltd";

  static string IImageFormatMetadata<Vp3File>.PrimaryExtension => ".vp3";
  static string[] IImageFormatMetadata<Vp3File>.FileExtensions => [".vp3"];
  static Vp3File IImageFormatReader<Vp3File>.FromSpan(ReadOnlySpan<byte> data) => Vp3Reader.FromSpan(data);

  static bool? IImageFormatMetadata<Vp3File>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 6 && header[..6].SequenceEqual(Signature) ? true : null;

  /// <summary>The needle path, as pyembroidery reads it.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The thread of each colour block.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  /// <summary>The rest of each block's thread record, or empty for single-colour rayon 40 throughout.</summary>
  public IReadOnlyList<Vp3ThreadDetail> ThreadDetails { get; init; } = [];

  /// <summary>The producer string of the file header.</summary>
  public string Producer { get; init; } = DefaultProducer;

  /// <summary>The file's notes and settings string.</summary>
  public string FileNotes { get; init; } = "";

  /// <summary>The design's notes and settings string.</summary>
  public string DesignNotes { get; init; } = "";

  /// <summary>The producer string of the design block.</summary>
  public string DesignProducer { get; init; } = DefaultProducer;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = EmbroideryCanvas.Size(Vp3Reader.FromSpan(header).Stitches);
      return new(width, height, 24, "Rgb24", "None");
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(Vp3File file) {
    ArgumentNullException.ThrowIfNull(file);
    return EmbroideryCanvas.Render(file.Stitches, file.Threads, "VP3");
  }

  public static Vp3File FromRawImage(RawImage image) => Vp3Writer.Digitize(image);

  public static byte[] ToBytes(Vp3File file) => Vp3Writer.ToBytes(file);
}
