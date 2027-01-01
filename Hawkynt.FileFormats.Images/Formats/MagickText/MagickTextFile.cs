using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.MagickText;

/// <summary>In-memory representation of ImageMagick's pixel enumeration, a line of text for every pixel.</summary>
[VerifiedBy(ConformanceOracle.ImageMagick)]
public sealed record MagickTextFile
  : IImageFormatReader<MagickTextFile>, IImageToRawImage<MagickTextFile>, IImageFromRawImage<MagickTextFile>,
    IImageFormatWriter<MagickTextFile>, IImageInfoReader<MagickTextFile>, IMultiImageFileFormat<MagickTextFile> {

  static string IImageFormatMetadata<MagickTextFile>.PrimaryExtension => ".txt";
  static string[] IImageFormatMetadata<MagickTextFile>.FileExtensions => [".txt"];
  static MagickTextFile IImageFormatReader<MagickTextFile>.FromSpan(ReadOnlySpan<byte> data) => MagickTextReader.FromSpan(data);
  static byte[] IImageFormatWriter<MagickTextFile>.ToBytes(MagickTextFile file) => MagickTextWriter.ToBytes(file);

  /// <summary>Whether these bytes open a pixel enumeration. Any other text is none, whatever its name.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var magic = MagickTextReader.Magic;
    if (header.Length < magic.Length)
      return magic.StartsWith(header) ? null : false;

    return header.StartsWith(magic);
  }

  /// <summary>The pictures, first to last.</summary>
  public IReadOnlyList<MagickTextImage> Images { get; init; } = [];

  /// <remarks>Counts the pictures in the bytes it is given.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return MagickTextReader.ReadInfo(header);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many pictures there are.</summary>
  public static int ImageCount(MagickTextFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Images.Count;
  }

  /// <summary>Draws the first picture.</summary>
  public static RawImage ToRawImage(MagickTextFile file) => ToRawImage(file, 0);

  /// <summary>Draws a picture in sRGB, with 8 bits to a sample or 16.</summary>
  public static RawImage ToRawImage(MagickTextFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    return MagickTextPainter.Draw(file.Images[index]);
  }

  /// <summary>Makes a file of one picture, grey or sRGB, with 8 bits to a sample or 16.</summary>
  public static MagickTextFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a file of several pictures.</summary>
  public static MagickTextFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    return new() { Images = [.. images.Select(MagickTextPainter.Make)] };
  }
}
