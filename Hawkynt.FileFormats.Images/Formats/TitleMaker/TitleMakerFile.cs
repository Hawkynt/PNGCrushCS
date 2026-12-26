using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Gif;

namespace FileFormat.TitleMaker;

/// <summary>A Title-Maker self-displaying DOS executable: a stub, four GIF displays and a little-endian offset index.</summary>
/// <remarks>
/// Layout from Oxford Computer Journals' TITLEMAK.ZIP (1991), checked against its DEMO.EXE; see SPEC.md. The stub is
/// never executed, and authoring needs a stub the caller supplies, because the shareware code is not ours to ship.
/// Reading is registered; writing is the typed <see cref="TitleMakerWriter"/>, not a registry target.
/// </remarks>
public sealed record TitleMakerFile : IImageFormatReader<TitleMakerFile>, IImageToRawImage<TitleMakerFile>, IImageFormatWriter<TitleMakerFile>, IMultiImageFileFormat<TitleMakerFile>, IImageInfoReader<TitleMakerFile> {

  /// <summary>The index of four absolute 32-bit offsets that ends every file.</summary>
  public const int IndexSize = 16;

  static string IImageFormatMetadata<TitleMakerFile>.PrimaryExtension => ".exe";
  static string[] IImageFormatMetadata<TitleMakerFile>.FileExtensions => [".exe"];
  static FormatCapability IImageFormatMetadata<TitleMakerFile>.Capabilities => FormatCapability.MultiImage;
  static TitleMakerFile IImageFormatReader<TitleMakerFile>.FromSpan(ReadOnlySpan<byte> data) => TitleMakerReader.FromSpan(data);
  static byte[] IImageFormatWriter<TitleMakerFile>.ToBytes(TitleMakerFile file) => TitleMakerWriter.ToBytes(file);

  /// <summary>Recognises the whole file only: an MZ stub, then GIF signatures at the four indexed offsets, each display ending in a trailer.</summary>
  /// <remarks>Answers <c>null</c>, not <c>false</c>, when it cannot tell, so a 64-byte header of a real file is still left to the reader.</remarks>
  static bool? IImageFormatMetadata<TitleMakerFile>.MatchesSignature(ReadOnlySpan<byte> header) => TitleMakerReader.TryReadIndex(header, out _) ? true : null;

  /// <summary>The DOS program ahead of the pictures, kept byte for byte and never run.</summary>
  public required byte[] Stub { get; init; }

  /// <summary>The four complete GIF streams, in <see cref="TitleMakerDisplay"/> order, kept byte for byte with any extension blocks.</summary>
  public required IReadOnlyList<byte[]> Displays { get; init; }

  public static int ImageCount(TitleMakerFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Displays.Count;
  }

  /// <summary>The VGA display, the richest of the four.</summary>
  public static RawImage ToRawImage(TitleMakerFile file) => ToRawImage(file, (int)TitleMakerDisplay.Vga);

  public static RawImage ToRawImage(TitleMakerFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= file.Displays.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    return ToRawImage(file, (TitleMakerDisplay)index);
  }

  public static RawImage ToRawImage(TitleMakerFile file, TitleMakerDisplay display) {
    ArgumentNullException.ThrowIfNull(file);
    var image = GifFile.ToRawImage(GifReader.FromBytes(file.Displays[(int)display]));
    foreach (var pixel in image.PixelData)
      if (pixel >= image.PaletteCount)
        throw new InvalidDataException($"Title-Maker {display} display uses colour {pixel} of a {image.PaletteCount}-colour table.");

    return image;
  }

  /// <summary>The VGA display's geometry and palette depth, from the index and the block structure alone; needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!TitleMakerReader.TryReadIndex(header, out var offsets))
      return null;

    try {
      var shape = TitleMakerGifStream.Check(header[(int)offsets[0]..(int)offsets[1]], TitleMakerDisplay.Vga);
      return new(shape.Width, shape.Height, System.Numerics.BitOperations.Log2((uint)shape.Colors), "Indexed", "GIF LZW", TitleMakerDisplays.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }
}
