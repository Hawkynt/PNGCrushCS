using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.XFace;

/// <summary>In-memory representation of an X-Face, the black and white portrait of 48x48 pixels in the header of a mail.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed record XFaceFile
  : IImageFormatReader<XFaceFile>, IImageToRawImage<XFaceFile>, IImageFromRawImage<XFaceFile>,
    IImageFormatWriter<XFaceFile>, IImageInfoReader<XFaceFile>, IMultiImageFileFormat<XFaceFile> {

  /// <summary>Pixels on each side of a face.</summary>
  public const int Side = 48;

  private static readonly byte[] _WhiteBlackPalette = [255, 255, 255, 0, 0, 0];

  static string IImageFormatMetadata<XFaceFile>.PrimaryExtension => ".xface";
  static string[] IImageFormatMetadata<XFaceFile>.FileExtensions => [".xface"];
  static VideoMode[] IImageFormatMetadata<XFaceFile>.VideoModes => [new("Default", [(Side, Side)], [2])];
  static XFaceFile IImageFormatReader<XFaceFile>.FromSpan(ReadOnlySpan<byte> data) => XFaceReader.FromSpan(data);
  static byte[] IImageFormatWriter<XFaceFile>.ToBytes(XFaceFile file) => XFaceWriter.ToBytes(file);

  /// <summary>Whether these bytes open an X-Face.</summary>
  /// <remarks>Only the name of the field is a signature. Digits without it look like any other text, so their file needs its extension.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => XFaceReader.MatchesSignature(header);

  /// <summary>The faces, first to last: a byte for each of the 48x48 pixels, 1 for black.</summary>
  public IReadOnlyList<byte[]> Faces { get; init; } = [];

  /// <summary>Whether <c>X-Face:</c> stands before the digits. A file of several faces is always written with it.</summary>
  public bool HasFieldName { get; init; }

  /// <remarks>Counts the faces in the bytes it is given.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return new(Side, Side, 1, "Monochrome", "compface", XFaceReader.ReadFields(header).Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many faces there are.</summary>
  public static int ImageCount(XFaceFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Faces.Count;
  }

  /// <summary>Draws the first face.</summary>
  public static RawImage ToRawImage(XFaceFile file) => ToRawImage(file, 0);

  /// <summary>Draws a face, black on white.</summary>
  public static RawImage ToRawImage(XFaceFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    return new() {
      Width = Side,
      Height = Side,
      Format = PixelFormat.Indexed8,
      PixelData = file.Faces[index][..],
      Palette = _WhiteBlackPalette[..],
      PaletteCount = 2,
    };
  }

  /// <summary>Makes a file of one face. The picture must have 48x48 pixels; what is darker than middle grey becomes black.</summary>
  public static XFaceFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a file of several faces.</summary>
  public static XFaceFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    return new() { Faces = [.. images.Select(_Threshold)], HasFieldName = images.Count > 1 };
  }

  private static byte[] _Threshold(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return image is { Width: Side, Height: Side }
      ? BilevelRows.Threshold(image, setWhenDark: true)
      : throw new ArgumentException($"An X-Face has {Side}x{Side} pixels, not {image.Width}x{image.Height}.", nameof(image));
  }
}
