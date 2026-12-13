using System;
using FileFormat.Core;

namespace FileFormat.MacPaint;

/// <summary>In-memory representation of a MacPaint image.</summary>
[VerifiedBy(ConformanceOracle.Recoil2Png, ConformanceOracle.ImageMagick, ConformanceOracle.IrfanView)]
public readonly record struct MacPaintFile : IImageFormatReader<MacPaintFile>, IImageToRawImage<MacPaintFile>, IImageFromRawImage<MacPaintFile>, IImageFormatWriter<MacPaintFile> {

  static string IImageFormatMetadata<MacPaintFile>.PrimaryExtension => ".mac";
  static string[] IImageFormatMetadata<MacPaintFile>.FileExtensions => [".mac", ".macp", ".pntg", ".pnt", ".paint", ".mpnt"];
  static MacPaintFile IImageFormatReader<MacPaintFile>.FromSpan(ReadOnlySpan<byte> data) => MacPaintReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<MacPaintFile>.VideoModes => [new("Default", [(576, 720)], [2])];
  static byte[] IImageFormatWriter<MacPaintFile>.ToBytes(MacPaintFile file) => MacPaintWriter.ToBytes(file);
  static bool? IImageFormatMetadata<MacPaintFile>.MatchesContent(ReadOnlySpan<byte> data) => MacPaintReader.HasPaintStructure(data) ? true : null;
  /// <summary>Image width in pixels (always 576).</summary>
  public int Width { get; init; }
  /// <summary>Image height in pixels (always 720).</summary>
  public int Height { get; init; }
  /// <summary>Header version (typically 0 or 2).</summary>
  public int Version { get; init; }
  /// <summary>38 brush patterns, 8 bytes each (304 bytes total).</summary>
  public byte[]? BrushPatterns { get; init; }
  /// <summary>1bpp packed pixel data, 72 bytes per row x 720 rows = 51840 bytes.</summary>
  public byte[] PixelData { get; init; }

  // A set bit is ink, and the paper it sits on is white — so index 0 is the paper, not the ink.
  private static readonly byte[] _BlackWhitePalette = [255, 255, 255, 0, 0, 0];

  public static RawImage ToRawImage(MacPaintFile file) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = PixelFormat.Indexed1,
    PixelData = file.PixelData[..],
    Palette = _BlackWhitePalette[..],
    PaletteCount = 2,
  };

  public static MacPaintFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Indexed1);
    if (image.Width != 576)
      throw new ArgumentException("MacPaint images must be exactly 576 pixels wide.", nameof(image));
    if (image.Height != 720)
      throw new ArgumentException("MacPaint images must be exactly 720 pixels tall.", nameof(image));

    return new() {
      Width = 576,
      Height = 720,
      PixelData = image.PixelData[..],
    };
  }
}
