using System;
using FileFormat.Core;
using FileFormat.QuakeLmp;

namespace FileFormat.QuakeMip;

/// <summary>A loose Quake or Half-Life miptex lump (.mip): one texture as WAD2, WAD3 and BSP files store it.</summary>
/// <remarks>
/// The file is the lump and nothing else: no WAD header and no magic. A Quake lump ends after its
/// fourth level and is drawn with the game's palette; a Half-Life lump carries its own palette after
/// that level. See SPEC.md and <see cref="MipTexLump"/>.
/// </remarks>
public readonly record struct QuakeMipFile
  : IImageFormatReader<QuakeMipFile>, IImageToRawImage<QuakeMipFile>,
    IImageFromRawImage<QuakeMipFile>, IImageFormatWriter<QuakeMipFile> {

  static string IImageFormatMetadata<QuakeMipFile>.PrimaryExtension => ".mip";
  static string[] IImageFormatMetadata<QuakeMipFile>.FileExtensions => [".mip"];
  static QuakeMipFile IImageFormatReader<QuakeMipFile>.FromSpan(ReadOnlySpan<byte> data) => QuakeMipReader.FromSpan(data);
  static byte[] IImageFormatWriter<QuakeMipFile>.ToBytes(QuakeMipFile file) => QuakeMipWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<QuakeMipFile>.VideoModes => [
    new("Default", [(IntegerRange.Any, IntegerRange.Any)], [256])
  ];

  /// <summary>Texture name, up to 15 characters. A leading <c>{</c> makes index 255 transparent in Half-Life.</summary>
  public string Name { get; init; }

  /// <summary>Width of the first level.</summary>
  public int Width { get; init; }

  /// <summary>Height of the first level.</summary>
  public int Height { get; init; }

  /// <summary>The first level, one palette index a pixel.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Levels one to three, each half the size of the one before.</summary>
  public byte[][] MipMaps { get; init; }

  /// <summary>Half-Life's RGB triplets, or <c>null</c> for a Quake lump, which takes the game's palette.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Whether this is a Half-Life lump that names index 255 transparent.</summary>
  public bool IsTransparent => this.Palette != null && this.Name is ['{', ..];

  public static RawImage ToRawImage(QuakeMipFile file) {
    var palette = new byte[256 * 3];
    var source = file.Palette ?? QuakeLmpFile.QuakePalette.ToPackedRgb();
    source.AsSpan(0, Math.Min(source.Length, palette.Length)).CopyTo(palette);

    byte[]? alpha = null;
    if (file.IsTransparent) {
      alpha = new byte[256];
      alpha.AsSpan().Fill(255);
      alpha[255] = 0;
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = file.PixelData[..],
      Palette = palette,
      PaletteCount = 256,
      AlphaTable = alpha,
    };
  }

  /// <summary>Builds a Half-Life lump, quantised to its own 256 colours, with the smaller levels sampled from the first.</summary>
  /// <remarks>
  /// The Half-Life layout is written because it keeps the picture's colours; a Quake lump could only
  /// hold them by being remapped to the game's palette. The smaller levels take every second,
  /// fourth and eighth pixel, which is what a texture with no smaller levels of its own can offer.
  /// </remarks>
  public static QuakeMipFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureIndexedAtMost(256);

    var palette = new byte[256 * 3];
    (image.Palette ?? []).AsSpan(0, Math.Min(image.Palette?.Length ?? 0, palette.Length)).CopyTo(palette);

    var mipMaps = new byte[MipTexLump.LevelCount - 1][];
    for (var level = 1; level < MipTexLump.LevelCount; ++level) {
      var w = image.Width >> level;
      var h = image.Height >> level;
      var mip = new byte[w * h];
      for (var y = 0; y < h; ++y)
        for (var x = 0; x < w; ++x)
          mip[y * w + x] = image.PixelData[(y << level) * image.Width + (x << level)];

      mipMaps[level - 1] = mip;
    }

    return new() {
      Name = "texture",
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
      MipMaps = mipMaps,
      Palette = palette,
    };
  }
}
