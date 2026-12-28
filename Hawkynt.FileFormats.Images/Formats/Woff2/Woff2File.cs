using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.TrueType;

namespace FileFormat.Woff2;

/// <summary>A font or a collection of fonts in the Web Open Font Format 2.0 (.woff2), each drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the W3C recommendation <em>WOFF File Format 2.0</em>, converted from its reference implementation, Google's
/// <c>woff2</c> (MIT).
/// <para/>
/// All tables lie in one Brotli stream, one after the other, and a directory of variable-length numbers says how long
/// each is. The outlines are taken apart before that: <c>glyf</c> becomes seven streams of like things, contour counts
/// here and coordinates there, with bounding boxes left out where they follow from the points, and <c>loca</c> goes
/// altogether. <c>hmtx</c> may leave out side bearings that are those of the outlines. A collection adds which tables
/// make up which font.
/// <para/>
/// Undoing this gives a font with the same outlines, not the same bytes: a point can be stored in more than one way,
/// and which one the original had is lost. The font that comes out here has, table for table, the bytes of the one the reference
/// implementation makes.
/// <para/>
/// Writing takes the outlines apart the same way, and stores them as they are where they do not follow the rules. As the
/// recommendation has it, a digital signature is dropped, since it would no longer be right, and <c>head</c> notes that
/// the font has been through a lossless conversion.
/// </remarks>
[FormatMagicBytes([0x77, 0x4F, 0x46, 0x32])]
[FormatMimeType("font/woff2", "application/font-woff2")]
[VerifiedBy(ConformanceOracle.FontTools)]
public sealed record Woff2File
  : IImageFormatReader<Woff2File>, IImageToRawImage<Woff2File>,
    IImageFromRawImage<Woff2File>, IImageFormatWriter<Woff2File>,
    IImageInfoReader<Woff2File>, IMultiImageFileFormat<Woff2File> {

  /// <summary>What a file opens with, <c>wOF2</c>.</summary>
  public const uint Signature = 0x774F4632;

  static string IImageFormatMetadata<Woff2File>.PrimaryExtension => ".woff2";
  static string[] IImageFormatMetadata<Woff2File>.FileExtensions => [".woff2"];
  static FormatCapability IImageFormatMetadata<Woff2File>.Capabilities => FormatCapability.MultiImage;
  static Woff2File IImageFormatReader<Woff2File>.FromSpan(ReadOnlySpan<byte> data) => Woff2Reader.FromSpan(data);
  static byte[] IImageFormatWriter<Woff2File>.ToBytes(Woff2File file) => Woff2Writer.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<Woff2File>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>The fonts inside: one, unless the file is a collection.</summary>
  public IReadOnlyList<SfntFont> Fonts { get; init; } = [];

  /// <summary>The major version of the font collection the file was made of, 1 or 2, or 0 where it is a single font.</summary>
  public int CollectionVersion { get; init; }

  /// <summary>The version its maker gave the file, which says nothing about the format.</summary>
  public ushort MajorVersion { get; init; }

  /// <inheritdoc cref="MajorVersion"/>
  public ushort MinorVersion { get; init; }

  /// <summary>The XML document about the font, in UTF-8; empty where there is none.</summary>
  public ReadOnlyMemory<byte> Metadata { get; init; }

  /// <summary>The private data; empty where there is none.</summary>
  public ReadOnlyMemory<byte> PrivateData { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (glyphs, fonts) = Woff2Reader.Measure(header);
      var (width, height) = TrueTypeRenderer.SheetSize(glyphs);
      return new(width, height, 32, "Rgba32", "Brotli", fonts);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many fonts the file holds.</summary>
  public static int ImageCount(Woff2File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Fonts.Count;
  }

  /// <summary>Draws the sheet of the first font.</summary>
  public static RawImage ToRawImage(Woff2File file) => ToRawImage(file, 0);

  /// <summary>Draws the sheet of one of the fonts.</summary>
  public static RawImage ToRawImage(Woff2File file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Fonts.Count);
    return file.Fonts[index].Draw();
  }

  /// <summary>A font whose one glyph is the picture as the TrueType writer traces it.</summary>
  public static Woff2File FromRawImage(RawImage image) => new() { Fonts = [SfntFont.FromRawImage(image)], MajorVersion = 1 };
}
