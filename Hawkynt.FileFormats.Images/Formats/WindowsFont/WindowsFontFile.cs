using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.WindowsFont;

/// <summary>Windows bitmap and vector fonts (.fnt, .fon), drawn as a sheet of characters for every size.</summary>
/// <remarks>
/// Built from Microsoft's <em>Windows Developer's Notes: Font-File Format</em> (Q65123) and the chapter
/// <em>Font File Format</em> of the Windows 3.1 Device Driver Kit, with Deark's <c>fnt.c</c> for version 1,
/// FreeType's <c>winfnt.c</c> for the libraries and Simon Tatham's <c>mkwinfont</c> for writing them.
/// <para/>
/// A font is a header of measures, a table of characters and their glyphs. Version 1, from Windows 1, keeps one
/// picture of all characters side by side. Version 2 keeps each character on its own, in strips of eight pixels
/// from top to bottom, and version 3 is the same with offsets of 32 bits. In any version a font may instead be
/// made of strokes: how far the pen moves right and down each time, and whether it is lifted for that.
/// <para/>
/// A .fnt file is one such font. A .fon file is a Windows library without code that has fonts as resources,
/// normally one typeface in several sizes. Each is an image of its own here.
/// <para/>
/// What is drawn is the sheet of the other bitmap fonts: sixteen characters to a row in stored order, white on
/// black, with nothing between them. A cell is as wide as the widest character, and narrower ones stand at its
/// left. Strokes are drawn one pixel wide on the grid the font was drawn on; where they reach out of their
/// character, as those of a j do, the cells are enlarged. The blank that versions 2 and 3 keep after the last
/// character is not shown.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-font-win")]
public sealed record WindowsFontFile
  : IImageFormatReader<WindowsFontFile>, IImageToRawImage<WindowsFontFile>,
    IImageFromRawImage<WindowsFontFile>, IImageFormatWriter<WindowsFontFile>,
    IImageInfoReader<WindowsFontFile>, IMultiImageFileFormat<WindowsFontFile> {

  /// <summary>How many characters there are to a row of the sheet.</summary>
  public const int SheetColumns = PcScreenFontFile.SheetColumns;

  /// <summary>How many rows a sheet of all 256 characters has.</summary>
  private const int _MostRows = 256 / SheetColumns;

  /// <summary>The character set of fonts whose characters are not letters of any alphabet.</summary>
  private const byte _SymbolCharacterSet = 2;

  /// <summary>Dots to the inch on a normal display.</summary>
  private const int _DisplayResolution = 96;

  static string IImageFormatMetadata<WindowsFontFile>.PrimaryExtension => ".fnt";
  static string[] IImageFormatMetadata<WindowsFontFile>.FileExtensions => [".fnt", ".fon"];
  static FormatCapability IImageFormatMetadata<WindowsFontFile>.Capabilities => FormatCapability.MultiImage;
  static WindowsFontFile IImageFormatReader<WindowsFontFile>.FromSpan(ReadOnlySpan<byte> data) => WindowsFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<WindowsFontFile>.ToBytes(WindowsFontFile file) => WindowsFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<WindowsFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open a font or a library that holds some.</summary>
  /// <remarks>A font has no signature but its version, so its whole header has to make sense. One cut off before that leaves the question open.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => WindowsFontLibrary.IsExecutable(header) ? WindowsFontLibrary.Matches(header) : WindowsFontHeader.Matches(header);

  /// <summary>What the fonts are kept in. A file without a container holds exactly one.</summary>
  public WindowsFontContainer Container { get; init; }

  /// <summary>The fonts, normally one typeface in several sizes.</summary>
  public IReadOnlyList<WindowsFontStrike> Strikes { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (MatchesSignature(header) != true)
      return null;

    try {
      var (width, height, count) = WindowsFontReader.Measure(header);
      return new ImageInfo(width, height, 1, "Indexed", "None", count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many fonts the file holds.</summary>
  public static int ImageCount(WindowsFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Strikes.Count;
  }

  /// <summary>Draws the sheet of the first font, white on black.</summary>
  public static RawImage ToRawImage(WindowsFontFile file) => ToRawImage(file, 0);

  /// <summary>Draws the sheet of one of the fonts, white on black.</summary>
  public static RawImage ToRawImage(WindowsFontFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Strikes.Count);
    return WindowsFontSheet.Draw(file.Strikes[index]);
  }

  /// <summary>Cuts a font out of a sheet of characters.</summary>
  /// <remarks>
  /// The cell is worked out as the PSF writer does it, but so that there are at most the 256 characters a
  /// Windows font can have. A picture whose width does not divide by sixteen is no sheet, and becomes a single
  /// character of its own size. The font is version 2, or version 3 where its glyphs take more than version 2
  /// can reach. A picture does not say which characters it shows, so they are numbered from zero as symbols.
  /// </remarks>
  public static WindowsFontFile FromRawImage(RawImage image) {
    var sheet = PcScreenFontFile.Cut(image, _MostRows);
    var (width, height, count, bytes) = (sheet.GlyphWidth, sheet.GlyphHeight, sheet.GlyphCount, sheet.BytesPerGlyph);
    if (width > ushort.MaxValue || height > ushort.MaxValue)
      throw new ArgumentException($"A Windows font measures characters in 16 bits, which is not enough for {width}x{height}.", nameof(image));

    var glyphs = new WindowsFontGlyph[count];
    for (var i = 0; i < count; ++i)
      glyphs[i] = new() { Width = (ushort)width, Bitmap = sheet.GlyphData.AsSpan(i * bytes, bytes).ToArray() };

    var fitsVersion2 = WindowsFontHeader.TableStart(0x200) + 4L * (count + 1) + (long)count * bytes <= ushort.MaxValue;
    return new() {
      Strikes = [new() {
        Version = fitsVersion2 ? (ushort)0x200 : (ushort)0x300,
        // One colour and a fixed width, as version 3 has it.
        Flags = fitsVersion2 ? 0u : 0x11u,
        Points = (ushort)Math.Clamp((height * 72 + _DisplayResolution / 2) / _DisplayResolution, 1, ushort.MaxValue),
        VerticalResolution = _DisplayResolution,
        HorizontalResolution = _DisplayResolution,
        Ascent = (ushort)height,
        CharacterSet = _SymbolCharacterSet,
        PixelWidth = (ushort)width,
        PixelHeight = (ushort)height,
        AverageWidth = (ushort)width,
        MaximumWidth = (ushort)width,
        BreakCharacter = (byte)(count > ' ' ? ' ' : 0),
        AbsoluteSpaceWidth = (ushort)width,
        FaceName = "Sheet",
        Glyphs = glyphs,
      }],
    };
  }
}
