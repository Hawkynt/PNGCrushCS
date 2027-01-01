using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.DosCodePageFont;

/// <summary>Screen fonts of DOS, Windows NT and the Linux console for several code pages (.cpi, .cpx, .cp), each drawn as a sheet of its characters. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.None)] // Deark and monobit turn the file into other fonts, not into this sheet; DosCodePageFontTests asks Deark.
public sealed record DosCodePageFontFile
  : IImageFormatReader<DosCodePageFontFile>, IImageToRawImage<DosCodePageFontFile>,
    IImageFromRawImage<DosCodePageFontFile>, IImageFormatWriter<DosCodePageFontFile>,
    IImageInfoReader<DosCodePageFontFile>, IMultiImageFileFormat<DosCodePageFontFile> {

  /// <summary>How many characters a font normally has.</summary>
  public const int Characters = 256;

  /// <summary>How wide a font normally is.</summary>
  public const int NormalWidth = 8;

  private const int _SheetWidth = PcScreenFontFile.SheetColumns * NormalWidth;
  private const int _SheetRows = Characters / PcScreenFontFile.SheetColumns;
  private const int _ScaledHeight = 16;

  /// <summary>The code page a font made from a picture is for: the one the hardware has without a font.</summary>
  private const int _HardwareCodePage = 437;

  static string IImageFormatMetadata<DosCodePageFontFile>.PrimaryExtension => ".cpi";
  static string[] IImageFormatMetadata<DosCodePageFontFile>.FileExtensions => [".cpi", ".cpx", ".cp", ".cp.gz"];
  static FormatCapability IImageFormatMetadata<DosCodePageFontFile>.Capabilities => FormatCapability.MultiImage;
  static DosCodePageFontFile IImageFormatReader<DosCodePageFontFile>.FromSpan(ReadOnlySpan<byte> data) => DosCodePageFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<DosCodePageFontFile>.ToBytes(DosCodePageFontFile file) => DosCodePageFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<DosCodePageFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open such a file, looking into packed ones.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => DosCodePageFontReader.Matches(header);

  /// <summary>How the file is laid out.</summary>
  public DosCodePageFontVariant Variant { get; init; }

  /// <summary>Whether the file is kept under gzip, as the Linux console does.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The code pages in the order of the file.</summary>
  public IReadOnlyList<DosCodePage> CodePages { get; init; } = [];

  /// <summary>What stands between the head of the file and its entries; normally empty.</summary>
  public byte[] LeadingData { get; init; } = [];

  /// <summary>What stands behind the last entry, normally a copyright text.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>The fonts of all code pages, each of which is a picture.</summary>
  public IEnumerable<DosCodePageFontStrike> Strikes => this.CodePages.SelectMany(static page => page.Strikes);

  /// <remarks>The number of fonts is known only from all entries, so the whole file has to be there.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = DosCodePageFontReader.FromSpan(header);
      var (width, height) = file.Strikes.First().SheetSize;
      return new ImageInfo(width, height, 1, "Indexed", file.IsCompressed ? "GZip" : "None", ImageCount(file));
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many fonts all code pages have together.</summary>
  public static int ImageCount(DosCodePageFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.CodePages.Sum(static page => page.Strikes.Count);
  }

  /// <summary>Draws the sheet of the first font, white on black.</summary>
  public static RawImage ToRawImage(DosCodePageFontFile file) => ToRawImage(file, 0);

  /// <summary>Draws the sheet of one of the fonts, sixteen characters to a row, white on black.</summary>
  public static RawImage ToRawImage(DosCodePageFontFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var strike = file.Strikes.ElementAt(index);
    return PcScreenFontFile.ToRawImage(new() {
      GlyphWidth = strike.Width,
      GlyphHeight = strike.Height,
      GlyphCount = strike.CharacterCount,
      GlyphData = strike.Bitmap,
    });
  }

  /// <summary>Cuts a font for code page 437 out of a sheet of 16x16 characters, or out of any picture scaled to one.</summary>
  public static DosCodePageFontFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var isSheet = image.Width == _SheetWidth && image.Height % _SheetRows == 0 && image.Height / _SheetRows is > 0 and <= byte.MaxValue;
    var height = isSheet ? image.Height / _SheetRows : _ScaledHeight;
    var lit = GlyphSheet.Sample(image, _SheetWidth, height * _SheetRows);
    var bitmap = new byte[Characters * height];
    for (var i = 0; i < lit.Length; ++i) {
      if (!lit[i])
        continue;

      var (y, x) = Math.DivRem(i, _SheetWidth);
      var character = y / height * PcScreenFontFile.SheetColumns + x / NormalWidth;
      bitmap[character * height + y % height] |= (byte)(0x80 >> x % NormalWidth);
    }

    return new() {
      CodePages = [new() {
        Number = _HardwareCodePage,
        Strikes = [new() { Width = NormalWidth, Height = (byte)height, CharacterCount = Characters, Bitmap = bitmap }],
      }],
    };
  }
}
