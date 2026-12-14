using System;
using FileFormat.Core;

namespace FileFormat.EdmicsC4;

/// <summary>In-memory representation of a EDMICS C4 fax image image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. No
/// specification, sample or reader of EDMICS C4 was found to check it against, so whether real C4
/// files look like this is unknown; a file another program wrote is not expected to open.
/// </remarks>
public readonly record struct EdmicsC4File : IImageFormatReader<EdmicsC4File>, IImageToRawImage<EdmicsC4File>, IImageFromRawImage<EdmicsC4File>, IImageFormatWriter<EdmicsC4File> {

  internal const int HeaderSize = 16;

  private static readonly byte[] _BlackWhitePalette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<EdmicsC4File>.PrimaryExtension => ".c4";
  static string[] IImageFormatMetadata<EdmicsC4File>.FileExtensions => [".c4"];
  static EdmicsC4File IImageFormatReader<EdmicsC4File>.FromSpan(ReadOnlySpan<byte> data) => EdmicsC4Reader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<EdmicsC4File>.VideoModes => [
    new("Default", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];
  static byte[] IImageFormatWriter<EdmicsC4File>.ToBytes(EdmicsC4File file) => EdmicsC4Writer.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(EdmicsC4File file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed1,
      PixelData = file.PixelData[..],
      Palette = _BlackWhitePalette[..],
      PaletteCount = 2,
    };
  }

  public static EdmicsC4File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Indexed1);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
