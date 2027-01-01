using System;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Scriptable Network Graphics (.sng), a PNG written out as text.</summary>
/// <remarks>
/// Every chunk of a PNG is a block the eye can read and an editor can change: the header, the palette, texts, gamma, and the pixels
/// as digits. So the picture is held as the <see cref="PngFile"/> it describes. Written after the manual and the sources of Eric S.
/// Raymond's <c>sng</c>, and checked against that program in both directions. The language is in <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatMagicBytes([0x23, 0x53, 0x4E, 0x47])] // "#SNG"
public readonly record struct SngFile
  : IImageFormatReader<SngFile>, IImageToRawImage<SngFile>, IImageFromRawImage<SngFile>, IImageFormatWriter<SngFile>,
    IImageInfoReader<SngFile> {

  static string IImageFormatMetadata<SngFile>.PrimaryExtension => ".sng";
  static string[] IImageFormatMetadata<SngFile>.FileExtensions => [".sng"];
  static SngFile IImageFormatReader<SngFile>.FromSpan(ReadOnlySpan<byte> data) => SngReader.FromSpan(data);
  static byte[] IImageFormatWriter<SngFile>.ToBytes(SngFile file) => SngWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<SngFile>.VideoModes => [new("Default", [(IntegerRange.Any, IntegerRange.Any)])];

  /// <summary>The PNG the text describes, with all its chunks.</summary>
  public required PngFile Picture { get; init; }

  /// <inheritdoc/>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => SngReader.ReadInfo(header);

  /// <summary>Gives the picture with its texts, colour profile and resolution.</summary>
  public static RawImage ToRawImage(SngFile file) => PngFile.ToRawImage(file.Picture);

  /// <summary>Makes a description of a picture. Indices get a byte each, so that they are one character in the text.</summary>
  public static SngFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return new() { Picture = PngFile.FromRawImage(image.Format is PixelFormat.Indexed1 or PixelFormat.Indexed4 ? image.EnsureFormat(PixelFormat.Indexed8) : image) };
  }
}
