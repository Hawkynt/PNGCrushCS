using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.TexFont;

/// <summary>A packed font of TeX (.pk), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the format's definition in Tomas Rokicki's <c>pktype.web</c>, which is free of copyright, and checked against
/// <c>gftopk</c>'s output. The layout is in <c>SPEC.md</c> beside this file.
/// <para/>
/// What is drawn is the sheet the BDF reader draws: sixteen glyphs to a row in stored order, white on black, each
/// where its offsets put it in a cell all of them fit in.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-tex-pk")]
public sealed record TexPackedFontFile
  : IImageFormatReader<TexPackedFontFile>, IImageToRawImage<TexPackedFontFile>,
    IImageFromRawImage<TexPackedFontFile>, IImageFormatWriter<TexPackedFontFile>,
    IImageInfoReader<TexPackedFontFile> {

  static string IImageFormatMetadata<TexPackedFontFile>.PrimaryExtension => ".pk";
  static string[] IImageFormatMetadata<TexPackedFontFile>.FileExtensions => [".pk"];
  static TexPackedFontFile IImageFormatReader<TexPackedFontFile>.FromSpan(ReadOnlySpan<byte> data) => TexPackedFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<TexPackedFontFile>.ToBytes(TexPackedFontFile file) => TexPackedFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<TexPackedFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open a packed font: its two bytes, a resolution and a command that may follow.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!header.StartsWith(TexPackedFontReader.Magic))
      return false;
    if (header.Length < 3 || header.Length <= 3 + header[2] + 16)
      return null;

    var measures = header.Slice(3 + header[2], 17);
    return BinaryPrimitives.ReadInt32BigEndian(measures) > 0
           && BinaryPrimitives.ReadInt32BigEndian(measures[8..]) > 0
           && BinaryPrimitives.ReadInt32BigEndian(measures[12..]) > 0
           && measures[16] <= TexPackedFontReader.NoOperation;
  }

  /// <summary>The font.</summary>
  public TexBitmapFont Font { get; init; } = new();

  /// <remarks>Each glyph states its size, so the file has to be there up to the last of them.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return TexBitmapFont.InfoOf(TexPackedFontReader.ReadBoxes(header), header.Length, "Packed");
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, white on black.</summary>
  public static RawImage ToRawImage(TexPackedFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Font.Draw();
  }

  /// <summary>Cuts a font for 10 points out of a glyph sheet; its characters are numbered from zero.</summary>
  public static TexPackedFontFile FromRawImage(RawImage image) => new() { Font = TexBitmapFont.Cut(image) };

  /// <summary>Packs a generic font as <c>gftopk</c> does: every glyph loses the blank space around it.</summary>
  public static TexPackedFontFile FromGenericFont(TexGenericFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return new() { Font = file.Font with { Glyphs = [.. file.Font.Glyphs.Select(glyph => glyph.Trim())] } };
  }
}
