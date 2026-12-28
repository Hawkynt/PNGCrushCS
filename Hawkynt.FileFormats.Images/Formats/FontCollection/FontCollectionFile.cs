using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.TrueType;

namespace FileFormat.FontCollection;

/// <summary>A TrueType or OpenType collection (.ttc, .otc): several fonts in one file, each drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the <em>Font Collections</em> section of Microsoft's OpenType specification, with fontTools'
/// <c>ttCollection.py</c> as the second opinion.
/// <para/>
/// A collection opens with the tag <c>ttcf</c>, a version, a count, and one offset for every font. At each offset is the
/// table directory of a font as it would stand at the start of a file of its own; only that the tables it points at may
/// also be those of another font. The fonts of a CJK family, which differ in a few glyphs and metrics, share all the
/// others that way. Version 2 adds where a digital signature of the whole file is.
/// <para/>
/// Fonts with <c>glyf</c> and with <c>CFF </c> or <c>CFF2</c> outlines may stand side by side. Each is an image of its own,
/// the sheet <see cref="TrueTypeFile"/> and <see cref="FileFormat.OpenTypeCff.OpenTypeCffFile"/> draw.
/// <para/>
/// Writing keeps every table of every font and stores equal ones once. A signature covers the bytes of the file it was
/// made for, so it is not written again: the version stays 2 and its fields are empty, as the specification has it for
/// a collection without one.
/// </remarks>
[FormatMagicBytes([0x74, 0x74, 0x63, 0x66])]
[FormatMimeType("font/collection")]
[VerifiedBy(ConformanceOracle.FontTools)]
public sealed record FontCollectionFile
  : IImageFormatReader<FontCollectionFile>, IImageToRawImage<FontCollectionFile>,
    IImageFromRawImage<FontCollectionFile>, IImageFormatWriter<FontCollectionFile>,
    IImageInfoReader<FontCollectionFile>, IMultiImageFileFormat<FontCollectionFile> {

  static string IImageFormatMetadata<FontCollectionFile>.PrimaryExtension => ".ttc";
  static string[] IImageFormatMetadata<FontCollectionFile>.FileExtensions => [".ttc", ".otc"];
  static FormatCapability IImageFormatMetadata<FontCollectionFile>.Capabilities => FormatCapability.MultiImage;
  static FontCollectionFile IImageFormatReader<FontCollectionFile>.FromSpan(ReadOnlySpan<byte> data) => FontCollectionReader.FromSpan(data);
  static byte[] IImageFormatWriter<FontCollectionFile>.ToBytes(FontCollectionFile file) => FontCollectionWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<FontCollectionFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>The major version of the header, 1 or 2; 2 has room for a signature.</summary>
  public int MajorVersion { get; init; } = 1;

  /// <summary>The fonts, in the order the file lists them.</summary>
  public IReadOnlyList<SfntFont> Fonts { get; init; } = [];

  /// <summary>The digital signature of the file that was read, empty where it had none. It is not written.</summary>
  public ReadOnlyMemory<byte> Signature { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FontCollectionReader.FromSpan(header);
      var (width, height) = file.Fonts[0].SheetSize;
      return new(width, height, 32, "Rgba32", "None", file.Fonts.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many fonts the collection holds.</summary>
  public static int ImageCount(FontCollectionFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Fonts.Count;
  }

  /// <summary>Draws the sheet of the first font.</summary>
  public static RawImage ToRawImage(FontCollectionFile file) => ToRawImage(file, 0);

  /// <summary>Draws the sheet of one of the fonts.</summary>
  public static RawImage ToRawImage(FontCollectionFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Fonts.Count);
    return file.Fonts[index].Draw();
  }

  /// <summary>A collection of one font, whose one glyph is the picture as the TrueType writer traces it.</summary>
  public static FontCollectionFile FromRawImage(RawImage image) => new() { Fonts = [SfntFont.FromRawImage(image)] };
}
