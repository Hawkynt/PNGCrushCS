using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.SpriteMaster;

/// <summary>A Sprite Master sprite: a QuickBASIC SCREEN 13 <c>GET</c> array, stored or run-length coded, with an optional
/// <c>.ARY</c> palette beside it.</summary>
/// <remarks>Layout and coding recovered from the 1991 distribution's samples; see SPEC.md.</remarks>
[FormatDetectionPriority(950)]
public sealed record SpriteMasterFile : IImageFormatReader<SpriteMasterFile>, IImageToRawImage<SpriteMasterFile>, IImageFromRawImage<SpriteMasterFile>, IImageFormatWriter<SpriteMasterFile>, IImageInfoReader<SpriteMasterFile> {

  public const int MaximumWidth = 320;
  public const int MaximumHeight = 200;

  static string IImageFormatMetadata<SpriteMasterFile>.PrimaryExtension => ".spr";
  static string[] IImageFormatMetadata<SpriteMasterFile>.FileExtensions => [".spr"];
  static SpriteMasterFile IImageFormatReader<SpriteMasterFile>.FromSpan(ReadOnlySpan<byte> data) => SpriteMasterReader.FromSpan(data);
  static SpriteMasterFile IImageFormatReader<SpriteMasterFile>.FromFile(FileInfo file) => SpriteMasterReader.FromFile(file);
  static byte[] IImageFormatWriter<SpriteMasterFile>.ToBytes(SpriteMasterFile file) => SpriteMasterWriter.ToBytes(file);
  static void IImageFormatWriter<SpriteMasterFile>.WriteCompanions(SpriteMasterFile file, FileInfo target) => SpriteMasterWriter.WriteCompanions(file, target);

  /// <summary>Claims a sprite only when its header agrees with itself: a compressed one by its word count, a stored one by its exact length and zero trailer.</summary>
  static bool? IImageFormatMetadata<SpriteMasterFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (!SpriteMasterReader.TryReadHeader(header, out var words, out var width, out var height))
      return null;
    if (words != 0)
      return words == SpriteMasterReader.ArrayBytes(width, height) / 2 ? true : null;

    var length = 2 + SpriteMasterReader.ArrayBytes(width, height);
    return header.Length == length && header[^1] == 0 && header[^2] == 0 ? true : null;
  }

  public required int Width { get; init; }
  public required int Height { get; init; }

  /// <summary>One palette index a pixel, rows top to bottom.</summary>
  public required byte[] PixelData { get; init; }

  /// <summary>The 768 six-bit DAC bytes of the palette found or given, or <c>null</c>.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Whether the sprite is run-length coded rather than stored.</summary>
  public bool Compressed { get; init; }

  /// <summary>Array bytes a compressed stream stopped short of, as in 3D45S; kept so the file writes back as it was.</summary>
  public int MissingBytes { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => SpriteMasterReader.TryReadHeader(header, out var words, out var width, out var height)
      ? new(width, height, 8, "Indexed", words == 0 ? "Stored" : "RLE")
      : null;

  public static RawImage ToRawImage(SpriteMasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i) {
      var dac = file.Palette?[i] ?? (byte)(i / 3 >> 2);
      palette[i] = (byte)((dac << 2) | (dac >> 4));
    }

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8, PixelData = file.PixelData[..], Palette = palette, PaletteCount = 256 };
  }

  public static SpriteMasterFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > MaximumWidth || image.Height is < 1 or > MaximumHeight)
      throw new InvalidDataException($"Sprite Master sprites are 1–{MaximumWidth} × 1–{MaximumHeight} pixels, not {image.Width}×{image.Height}.");

    var indexed = image.Format == PixelFormat.Indexed8 ? image : image.EnsureIndexedAtMost(256);
    var count = Math.Min(256, indexed.PaletteCount > 0 ? indexed.PaletteCount : (indexed.Palette?.Length ?? 0) / 3);
    var palette = new byte[768];
    for (var i = 0; i < count * 3; ++i)
      palette[i] = (byte)(indexed.Palette![i] >> 2);

    var file = new SpriteMasterFile { Width = image.Width, Height = image.Height, PixelData = indexed.PixelData[..], Palette = palette };
    var compressed = file with { Compressed = true };
    return SpriteMasterWriter.ToBytes(compressed).Length < SpriteMasterWriter.ToBytes(file).Length ? compressed : file;
  }

  public static SpriteMasterFile FromRawImage(RawImage image, FileInfo target) => FromRawImage(image);
}
