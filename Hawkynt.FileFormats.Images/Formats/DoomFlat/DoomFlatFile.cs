using System;
using FileFormat.Core;
using FileFormat.DoomPicture;

namespace FileFormat.DoomFlat;

/// <summary>In-memory representation of a Doom flat texture lump image.</summary>
/// <remarks>
/// A flat is 64x64 bytes of palette indices and carries no palette; it is drawn with Doom's PLAYPAL,
/// the table the Doom picture reader uses too (<see cref="DoomPlaypal"/>).
/// </remarks>
public readonly record struct DoomFlatFile : IImageFormatReader<DoomFlatFile>, IImageToRawImage<DoomFlatFile>, IImageFromRawImage<DoomFlatFile>, IImageFormatWriter<DoomFlatFile> {

  internal const int FixedWidth = 64;
  internal const int FixedHeight = 64;
  internal const int FileSize = 4096;

  static string IImageFormatMetadata<DoomFlatFile>.PrimaryExtension => ".flat";
  static string[] IImageFormatMetadata<DoomFlatFile>.FileExtensions => [".flat"];
  static DoomFlatFile IImageFormatReader<DoomFlatFile>.FromSpan(ReadOnlySpan<byte> data) => DoomFlatReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<DoomFlatFile>.VideoModes => [
    new("Default", [(64, 64)], [256], _FixedPalettes)
  ];
  static byte[] IImageFormatWriter<DoomFlatFile>.ToBytes(DoomFlatFile file) => DoomFlatWriter.ToBytes(file);

  /// <summary>Doom's PLAYPAL, offered by the Save-As dialog: a flat can only hold its indices.</summary>
  private static readonly FixedPalette[] _FixedPalettes = [DoomPlaypal.ToFixedPalette("DOOM PLAYPAL")];

  public int Width => FixedWidth;
  public int Height => FixedHeight;
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(DoomFlatFile file) {
    return new() {
      Width = FixedWidth,
      Height = FixedHeight,
      Format = PixelFormat.Indexed8,
      PixelData = file.PixelData[..],
      Palette = DoomPlaypal.ToRgb(),
      PaletteCount = 256,
    };
  }

  public static DoomFlatFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureIndexed(PixelFormat.Indexed8, DoomPlaypal.ToRgb());
    if (image.Width != FixedWidth || image.Height != FixedHeight)
      throw new ArgumentException($"Expected {FixedWidth}x{FixedHeight} but got {image.Width}x{image.Height}.", nameof(image));

    return new() { PixelData = image.PixelData[..] };
  }
}
