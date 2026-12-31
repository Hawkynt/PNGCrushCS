using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.TheDrawFont;

/// <summary>Fonts of TheDraw (.tdf), letters made of characters of a text screen. Every font is a frame. See SPEC.md.</summary>
[FormatMagicBytes([
  0x13, (byte)'T', (byte)'h', (byte)'e', (byte)'D', (byte)'r', (byte)'a', (byte)'w', (byte)' ',
  (byte)'F', (byte)'O', (byte)'N', (byte)'T', (byte)'S', (byte)' ', (byte)'f', (byte)'i', (byte)'l', (byte)'e', 0x1A])]
[VerifiedBy(ConformanceOracle.None)]
public sealed record TheDrawFontFile :
  IImageFormatReader<TheDrawFontFile>, IImageFormatWriter<TheDrawFontFile>,
  IImageToRawImage<TheDrawFontFile>, IImageFromRawImage<TheDrawFontFile>,
  IImageInfoReader<TheDrawFontFile>, IMultiImageFileFormat<TheDrawFontFile> {

  internal const string FormatName = "TheDraw font";

  internal static ReadOnlySpan<byte> Signature => "\u0013TheDraw FONTS file\u001A"u8;

  static string IImageFormatMetadata<TheDrawFontFile>.PrimaryExtension => ".tdf";
  static string[] IImageFormatMetadata<TheDrawFontFile>.FileExtensions => [".tdf"];
  static FormatCapability IImageFormatMetadata<TheDrawFontFile>.Capabilities => FormatCapability.MultiImage;
  static TheDrawFontFile IImageFormatReader<TheDrawFontFile>.FromSpan(ReadOnlySpan<byte> data) => TheDrawFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<TheDrawFontFile>.ToBytes(TheDrawFontFile file) => TheDrawFontWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<TheDrawFontFile>.VideoModes => [
    new("Sheet of letters", [.. Enumerable.Range(1, TheDrawFontSheet.FullRows).Select(static down => (_Steps(TheDrawFontSheet.LettersPerRow * 8, TheDrawFontSheet.MaxColumns), _Steps(down * 16, TheDrawFontSheet.MaxRows)))], [TextScreenPainter.Colors]),
    new("One letter", [(_Steps(8, TheDrawFontSheet.MaxColumns), _Steps(16, TheDrawFontSheet.MaxRows))], [TextScreenPainter.Colors]),
  ];

  private static IntegerRange _Steps(int step, int count) => new(step, step * count, step);

  /// <summary>The fonts.</summary>
  public IReadOnlyList<TheDrawFont> Fonts { get; init; } = [];

  /// <summary>What follows the last font, such as a SAUCE record; normally empty.</summary>
  public byte[] TrailingData { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = TheDrawFontReader.FromSpan(header);
      var (width, height) = TheDrawFontSheet.SizeOf(file.Fonts[0]);
      return new(width, height, 4, "Indexed", "None", file.Fonts.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many fonts the file holds.</summary>
  public static int ImageCount(TheDrawFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Fonts.Count;
  }

  /// <summary>Draws the letters of the first font.</summary>
  public static RawImage ToRawImage(TheDrawFontFile file) => ToRawImage(file, 0);

  /// <summary>Draws the letters of one of the fonts.</summary>
  public static RawImage ToRawImage(TheDrawFontFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Fonts.Count);
    return TheDrawFontSheet.Draw(file.Fonts[index], SauceRecord.Detach(file.TrailingData, out _)?.ToMetadata());
  }

  /// <summary>Makes a font of a picture that is a sheet of letters.</summary>
  public static TheDrawFontFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return new() { Fonts = [TheDrawFontSheet.Cut(image)] };
  }
}
