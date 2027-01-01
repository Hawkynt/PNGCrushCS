using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.TexFont;

/// <summary>A generic font (.gf), the bitmap font Metafont writes, drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the format's definition in David Fuchs' <c>gftype.web</c>, which is free of copyright, and checked against
/// Metafont's own output. The layout is in <c>SPEC.md</c> beside this file. The sheet is that of <see cref="TexPackedFontFile"/>.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-tex-gf")]
public sealed record TexGenericFontFile
  : IImageFormatReader<TexGenericFontFile>, IImageToRawImage<TexGenericFontFile>,
    IImageFromRawImage<TexGenericFontFile>, IImageFormatWriter<TexGenericFontFile>,
    IImageInfoReader<TexGenericFontFile> {

  static string IImageFormatMetadata<TexGenericFontFile>.PrimaryExtension => ".gf";
  static string[] IImageFormatMetadata<TexGenericFontFile>.FileExtensions => [".gf"];
  static TexGenericFontFile IImageFormatReader<TexGenericFontFile>.FromSpan(ReadOnlySpan<byte> data) => TexGenericFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<TexGenericFontFile>.ToBytes(TexGenericFontFile file) => TexGenericFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<TexGenericFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open a generic font: its two bytes and, behind the note, a command that may follow.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!header.StartsWith(TexGenericFontReader.Magic))
      return false;
    if (header.Length < 3 || header.Length <= 3 + header[2])
      return null;

    return header[3 + header[2]] is TexGenericFontReader.Begin or TexGenericFontReader.BeginShort or TexGenericFontReader.Postamble
      or >= TexGenericFontReader.FirstSpecial and <= TexGenericFontReader.NoOperation;
  }

  /// <summary>The font. A box is the one the file states, which may have blank space in it.</summary>
  public TexBitmapFont Font { get; init; } = new();

  /// <summary>Characters the font has measures for but no glyph.</summary>
  public IReadOnlyList<TexFontMeasures> MeasuresOnly { get; init; } = [];

  /// <remarks>The boxes stand with the glyphs, so the whole file is needed.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return TexBitmapFont.InfoOf(TexGenericFontReader.ReadBoxes(header), header.Length, "RLE");
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, white on black.</summary>
  public static RawImage ToRawImage(TexGenericFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Font.Draw();
  }

  /// <summary>Cuts a font for 10 points out of a glyph sheet; its characters are numbered from zero.</summary>
  public static TexGenericFontFile FromRawImage(RawImage image) => new() { Font = TexBitmapFont.Cut(image) };

  /// <summary>Unpacks a packed font, as <c>pktogf</c> does.</summary>
  public static TexGenericFontFile FromPackedFont(TexPackedFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return new() { Font = file.Font };
  }
}

/// <summary>The measures all characters share whose codes are the same modulo 256.</summary>
/// <param name="Residue">The code modulo 256.</param>
/// <param name="TfmWidth">As <see cref="TexFontGlyph.TfmWidth"/>.</param>
/// <param name="AdvanceX">As <see cref="TexFontGlyph.AdvanceX"/>.</param>
/// <param name="AdvanceY">As <see cref="TexFontGlyph.AdvanceY"/>.</param>
public readonly record struct TexFontMeasures(byte Residue, int TfmWidth, int AdvanceX, int AdvanceY);
