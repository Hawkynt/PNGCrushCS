using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.FigletFont;

/// <summary>How the characters of a font are stored.</summary>
public enum FigletEncoding {

  /// <summary>UTF-8, or nothing but ASCII.</summary>
  Utf8,

  /// <summary>ISO 8859-1, a byte a character.</summary>
  Latin1,

  /// <summary>Code page 437 of the IBM PC, a byte a character.</summary>
  Cp437,
}

/// <summary>Fonts of FIGlet (.flf) and TOIlet (.tlf), letters made of characters. See SPEC.md.</summary>
/// <remarks>The first frame has the letters every font has, each further one up to 256 of the others.</remarks>
[VerifiedBy(ConformanceOracle.None)] // figlet and toilet read written fonts, FigletFontFileTests runs both; what they print is text and no picture.
public sealed record FigletFontFile :
  IImageFormatReader<FigletFontFile>, IImageFormatWriter<FigletFontFile>,
  IImageToRawImage<FigletFontFile>, IImageFromRawImage<FigletFontFile>,
  IImageInfoReader<FigletFontFile>, IMultiImageFileFormat<FigletFontFile> {

  internal const string FormatName = "FIGlet font";

  internal const string CommentKey = "Comment";

  /// <summary>Letters to a frame behind the first.</summary>
  private const int _LettersPerFrame = 256;

  static string IImageFormatMetadata<FigletFontFile>.PrimaryExtension => ".flf";
  static string[] IImageFormatMetadata<FigletFontFile>.FileExtensions => [".flf", ".tlf"];
  static FormatCapability IImageFormatMetadata<FigletFontFile>.Capabilities => FormatCapability.MultiImage;
  static bool? IImageFormatMetadata<FigletFontFile>.MatchesSignature(ReadOnlySpan<byte> header) => FigletFontReader.HasSignature(header);
  static FigletFontFile IImageFormatReader<FigletFontFile>.FromSpan(ReadOnlySpan<byte> data) => FigletFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<FigletFontFile>.ToBytes(FigletFontFile file) => FigletFontWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<FigletFontFile>.VideoModes => [
    new("Sheet of letters", [.. Enumerable.Range(1, FigletFontCutter.FullRows).Select(static down => (_Steps(FigletFontSheet.LettersPerRow * 8, FigletFontCutter.MaxColumns), _Steps(down * 16, FigletFontCutter.MaxRows)))], [16]),
    new("One letter", [(_Steps(8, FigletFontCutter.MaxColumns), _Steps(16, FigletFontCutter.MaxRows))], [16]),
  ];

  private static IntegerRange _Steps(int step, int count) => new(step, step * count, step);

  /// <summary>The first line.</summary>
  public required FigletHeader Header { get; init; }

  /// <summary>The lines between the first one and the letters.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary>The letters: 95 of ASCII, seven German ones, then those with a tag.</summary>
  public IReadOnlyList<FigletLetter> Letters { get; init; } = [];

  /// <summary>How the characters are stored.</summary>
  public FigletEncoding Encoding { get; init; }

  /// <summary>What ends a line.</summary>
  public string LineEnd { get; init; } = "\n";

  /// <summary>Whether the last line ends as the others do.</summary>
  public bool IsLastLineEnded { get; init; } = true;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FigletFontReader.FromSpan(header);
      var (width, height) = FigletFontSheet.SizeOf(file._LettersOf(0), file.Header);
      return new(width, height, 4, "Indexed", "None", ImageCount(file));
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many sheets the letters take.</summary>
  public static int ImageCount(FigletFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return 1 + (Math.Max(file.Letters.Count - FigletLetter.RequiredCount, 0) + _LettersPerFrame - 1) / _LettersPerFrame;
  }

  private IReadOnlyList<FigletLetter> _LettersOf(int frame) => frame == 0
    ? [.. this.Letters.Take(FigletLetter.RequiredCount)]
    : [.. this.Letters.Skip(FigletLetter.RequiredCount + (frame - 1) * _LettersPerFrame).Take(_LettersPerFrame)];

  /// <summary>Draws the letters every font has.</summary>
  public static RawImage ToRawImage(FigletFontFile file) => ToRawImage(file, 0);

  /// <summary>Draws one of the sheets.</summary>
  public static RawImage ToRawImage(FigletFontFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    return FigletFontSheet.Draw(
      file._LettersOf(index), file.Header,
      file.Comments.Count == 0 ? null : new() { TextEntries = [new(CommentKey, string.Join('\n', file.Comments))] });
  }

  /// <summary>Makes a font of a picture that is a sheet of letters.</summary>
  public static FigletFontFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return FigletFontCutter.Cut(image);
  }
}
