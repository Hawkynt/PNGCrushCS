using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.PcScreenFont;
using FileFormat.TexFont;
using FileFormat.UnifontHex;

namespace FileFormat.GrubFont;

/// <summary>A font of the boot loader GRUB 2 (.pf2), drawn as a sheet of its glyphs. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.None)] // Deark draws a chart by code point and monobit a font, neither this sheet; GrubFontTests asks Deark.
[FormatMagicBytes([0x46, 0x49, 0x4C, 0x45, 0x00, 0x00, 0x00, 0x04, 0x50, 0x46, 0x46, 0x32])]
public sealed record GrubFontFile
  : IImageFormatReader<GrubFontFile>, IImageToRawImage<GrubFontFile>,
    IImageFromRawImage<GrubFontFile>, IImageFormatWriter<GrubFontFile>,
    IImageInfoReader<GrubFontFile> {

  static string IImageFormatMetadata<GrubFontFile>.PrimaryExtension => ".pf2";
  static string[] IImageFormatMetadata<GrubFontFile>.FileExtensions => [".pf2"];
  static GrubFontFile IImageFormatReader<GrubFontFile>.FromSpan(ReadOnlySpan<byte> data) => GrubFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<GrubFontFile>.ToBytes(GrubFontFile file) => GrubFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<GrubFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>What GRUB calls the font, such as <c>Unifont Regular 16</c>.</summary>
  public string? Name { get; init; }

  /// <summary>The name of the family, such as <c>Unifont</c>.</summary>
  public string? Family { get; init; }

  /// <summary><c>normal</c> or <c>bold</c>.</summary>
  public string? Weight { get; init; }

  /// <summary><c>normal</c> or <c>italic</c>.</summary>
  public string? Slant { get; init; }

  /// <summary>The size in points.</summary>
  public int? PointSize { get; init; }

  /// <summary>Rows above the baseline.</summary>
  public int? Ascent { get; init; }

  /// <summary>Rows below the baseline.</summary>
  public int? Descent { get; init; }

  /// <summary>Sections the format does not define.</summary>
  public IReadOnlyList<GrubFontSection> OtherSections { get; init; } = [];

  /// <summary>The glyphs in the order of the index, which is that of their code points.</summary>
  public IReadOnlyList<GrubFontGlyph> Glyphs { get; init; } = [];

  /// <summary>The box of one cell of the sheet: the smallest all glyphs fit in.</summary>
  public BdfFontBox Cell => TexBitmapFont.CellOf(this.Glyphs.Select(static glyph => glyph.Box));

  /// <remarks>Each glyph states its size, so the whole file has to be there.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = GrubFontReader.ReadSheetSize(header);
      return width == 0 || height == 0 ? null : new ImageInfo(width, height, 1, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, sixteen to a row, white on black.</summary>
  public static RawImage ToRawImage(GrubFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return BdfFontFile.ToRawImage(new() {
      Glyphs = [.. file.Glyphs.Select(static glyph => new BdfFontGlyph { Box = glyph.Box, Bitmap = glyph.Bitmap })],
    });
  }

  /// <summary>Cuts a font out of a glyph sheet, with the cells the PSF writer finds.</summary>
  public static GrubFontFile FromRawImage(RawImage image) {
    var sheet = PcScreenFontFile.FromRawImage(image);
    var (width, height, bytes) = (sheet.GlyphWidth, sheet.GlyphHeight, sheet.BytesPerGlyph);
    if (width > short.MaxValue || height > short.MaxValue)
      throw new ArgumentException($"GRUB has no glyphs of {width}x{height} pixels.", nameof(image));

    var cell = new BdfFontBox(width, height, 0, 0);
    var glyphs = new GrubFontGlyph[sheet.GlyphCount];
    for (var i = 0; i < glyphs.Length; ++i) {
      var glyph = new TexFontGlyph { Box = cell, Bitmap = sheet.GlyphData.AsSpan(i * bytes, bytes).ToArray() }.Trim();
      glyphs[i] = new() {
        CodePoint = UnicodeNumbering.CodePointOf(i),
        AdvanceWidth = width,
        Box = glyph.Box.IsEmpty ? default : glyph.Box,
        Bitmap = glyph.Bitmap,
      };
    }

    if (TexBitmapFont.CellOf(glyphs.Select(static glyph => glyph.Box)) != cell)
      glyphs[0] = glyphs[0] with { Box = cell, Bitmap = sheet.GlyphData[..bytes] };

    return new() {
      Name = $"Sheet Regular {height}",
      Family = "Sheet",
      Weight = "normal",
      Slant = "normal",
      PointSize = height,
      Ascent = height,
      Descent = 0,
      Glyphs = glyphs,
    };
  }
}
