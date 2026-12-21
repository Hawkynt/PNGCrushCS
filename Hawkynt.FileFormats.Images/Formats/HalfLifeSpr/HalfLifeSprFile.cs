using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.HalfLifeSpr;

/// <summary>How the engine blends a Half-Life sprite (<c>texFormat</c>).</summary>
public enum HalfLifeSprTextureFormat {
  /// <summary><c>SPR_NORMAL</c>: opaque.</summary>
  Normal = 0,
  /// <summary><c>SPR_ADDITIVE</c>: added onto the scene; stored opaque.</summary>
  Additive = 1,
  /// <summary><c>SPR_INDEXALPHA</c>: every pixel has the colour of palette entry 255 and its index as opacity.</summary>
  IndexAlpha = 2,
  /// <summary><c>SPR_ALPHTEST</c>: index 255 is transparent.</summary>
  AlphaTest = 3,
}

/// <summary>How a frame entry is stored.</summary>
public enum HalfLifeSprFrameType {
  /// <summary><c>SPR_SINGLE</c>: one picture.</summary>
  Single = 0,
  /// <summary><c>SPR_GROUP</c>: an animated group with cumulative intervals.</summary>
  Group = 1,
  /// <summary>A group of eight pictures, one for each viewing angle, as Xash3D reads it.</summary>
  Angled = 2,
}

/// <summary>One picture of a sprite.</summary>
/// <param name="OriginX">The horizontal origin, negative to the left of the hot spot as sprgen writes it.</param>
/// <param name="OriginY">The vertical origin.</param>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows.</param>
/// <param name="Pixels">Palette indices, rows from the top.</param>
public sealed record HalfLifeSprPicture(int OriginX, int OriginY, int Width, int Height, byte[] Pixels);

/// <summary>A frame entry: a single picture, or a group of them with the cumulative time each ends at.</summary>
public sealed record HalfLifeSprFrame(HalfLifeSprFrameType Type, float[] Intervals, HalfLifeSprPicture[] Pictures);

/// <summary>A Half-Life sprite, IDSP version 2 (<c>.spr</c>).</summary>
/// <remarks>
/// The Quake sprite header with a <c>texFormat</c> word after the orientation type, then the palette
/// inside the file (a 16-bit count and that many RGB triplets), then the frames. Every picture is
/// one image, group members included. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(90)]
public readonly record struct HalfLifeSprFile
  : IImageFormatReader<HalfLifeSprFile>, IImageToRawImage<HalfLifeSprFile>, IImageFromRawImage<HalfLifeSprFile>,
    IImageFormatWriter<HalfLifeSprFile>, IMultiImageFileFormat<HalfLifeSprFile>, IImageInfoReader<HalfLifeSprFile> {

  /// <summary><c>IDSP</c> read as a little-endian word.</summary>
  public const uint Magic = 0x50534449;

  /// <summary><c>SPRITE_VERSION</c> in Half-Life's sprgen; Quake sprites are 1.</summary>
  public const int Version = 2;

  /// <summary>The header before the palette count.</summary>
  public const int HeaderSize = 40;

  static string IImageFormatMetadata<HalfLifeSprFile>.PrimaryExtension => ".spr";
  static string[] IImageFormatMetadata<HalfLifeSprFile>.FileExtensions => [".spr"];
  static FormatCapability IImageFormatMetadata<HalfLifeSprFile>.Capabilities => FormatCapability.MultiImage;
  static HalfLifeSprFile IImageFormatReader<HalfLifeSprFile>.FromSpan(ReadOnlySpan<byte> data) => HalfLifeSprReader.FromSpan(data);
  static byte[] IImageFormatWriter<HalfLifeSprFile>.ToBytes(HalfLifeSprFile file) => HalfLifeSprWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<HalfLifeSprFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, 4096), new IntegerRange(1, 4096))], [new IntegerRange(2, 256)])
  ];

  /// <summary><c>IDSP</c> and version 2; a Quake sprite (version 1) is left to its own reader.</summary>
  static bool? IImageFormatMetadata<HalfLifeSprFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && HalfLifeSprReader.ReadUInt32(header, 0) == Magic && HalfLifeSprReader.ReadUInt32(header, 4) == Version;

  /// <summary>Orientation: 0 parallel upright, 1 facing upright, 2 parallel, 3 oriented, 4 parallel oriented.</summary>
  public int SpriteType { get; init; }

  public HalfLifeSprTextureFormat TextureFormat { get; init; }

  public float BoundingRadius { get; init; }

  /// <summary>The largest picture's width, as the header states it.</summary>
  public int MaxWidth { get; init; }

  /// <summary>The largest picture's height, as the header states it.</summary>
  public int MaxHeight { get; init; }

  public float BeamLength { get; init; }

  /// <summary>0 synchronised, 1 random (sprgen's default).</summary>
  public int SyncType { get; init; }

  /// <summary>The palette as RGB triplets, at most 256 entries.</summary>
  public byte[] Palette { get; init; }

  public IReadOnlyList<HalfLifeSprFrame> Frames { get; init; }

  /// <summary>Every picture in file order, group members included.</summary>
  public IEnumerable<HalfLifeSprPicture> Pictures {
    get {
      foreach (var frame in this.Frames)
        foreach (var picture in frame.Pictures)
          yield return picture;
    }
  }

  public static int ImageCount(HalfLifeSprFile file) {
    var count = 0;
    foreach (var frame in file.Frames)
      count += frame.Pictures.Length;

    return count;
  }

  public static RawImage ToRawImage(HalfLifeSprFile file) => ToRawImage(file, 0);

  /// <summary>One picture, its palette and transparency as the texture format draws it.</summary>
  public static RawImage ToRawImage(HalfLifeSprFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    HalfLifeSprPicture? picture = null;
    var at = 0;
    foreach (var p in file.Pictures)
      if (at++ == index) {
        picture = p;
        break;
      }

    if (picture == null)
      throw new ArgumentOutOfRangeException(nameof(index));

    var palette = new byte[768];
    file.Palette.AsSpan(0, Math.Min(file.Palette.Length, 768)).CopyTo(palette);
    byte[]? alpha = null;
    switch (file.TextureFormat) {
      case HalfLifeSprTextureFormat.IndexAlpha:
        // The engine's gradient palette: entry 255's colour everywhere, the index as opacity.
        for (var i = 0; i < 255; ++i)
          palette.AsSpan(765, 3).CopyTo(palette.AsSpan(i * 3));

        alpha = new byte[256];
        for (var i = 0; i < 256; ++i)
          alpha[i] = (byte)i;
        break;
      case HalfLifeSprTextureFormat.AlphaTest:
        // The engine's masked palette: entry 255 is clear black.
        palette.AsSpan(765, 3).Clear();
        alpha = new byte[256];
        alpha.AsSpan(0, 255).Fill(255);
        break;
    }

    return new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = PixelFormat.Indexed8,
      PixelData = picture.Pixels[..],
      Palette = palette,
      PaletteCount = 256,
      AlphaTable = alpha,
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize || HalfLifeSprReader.ReadUInt32(header, 0) != Magic || HalfLifeSprReader.ReadUInt32(header, 4) != Version)
      return null;

    var frames = (int)HalfLifeSprReader.ReadUInt32(header, 28);
    return new((int)HalfLifeSprReader.ReadUInt32(header, 20), (int)HalfLifeSprReader.ReadUInt32(header, 24), 8, "Indexed8", "None", Math.Max(frames, 1));
  }

  /// <summary>
  /// A one-frame parallel sprite as sprgen would make it: centred origin, random sync, the
  /// bounding radius from the half sizes. A picture with transparency becomes an alpha-tested
  /// sprite with index 255 clear, anything else a normal one with up to 256 colours.
  /// </summary>
  public static HalfLifeSprFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentOutOfRangeException(nameof(image), "A sprite needs at least one pixel.");

    var count = image.Width * image.Height;
    byte[] pixels;
    var palette = new byte[768];
    HalfLifeSprTextureFormat format;
    if (image.HasAlpha) {
      var bgra = image.ToBgra32();
      var quantized = ColorQuantizer.Quantize(bgra, count, 255);
      for (var i = 0; i < quantized.Count; ++i) {
        palette[i * 3] = quantized.Palette[i * 3];
        palette[i * 3 + 1] = quantized.Palette[i * 3 + 1];
        palette[i * 3 + 2] = quantized.Palette[i * 3 + 2];
      }

      pixels = new byte[count];
      for (var i = 0; i < count; ++i)
        pixels[i] = bgra[i * 4 + 3] < 128 ? (byte)255 : (byte)quantized.Indices[i];

      format = HalfLifeSprTextureFormat.AlphaTest;
    } else {
      var indexed = image.EnsureIndexedAtMost(256);
      pixels = indexed.PixelData.AsSpan(0, count).ToArray();
      indexed.Palette?.AsSpan(0, Math.Min(indexed.Palette.Length, 768)).CopyTo(palette);
      format = HalfLifeSprTextureFormat.Normal;
    }

    return new() {
      SpriteType = 2,
      TextureFormat = format,
      BoundingRadius = BoundingRadiusFor(image.Width, image.Height),
      MaxWidth = image.Width,
      MaxHeight = image.Height,
      SyncType = 1,
      Palette = palette,
      Frames = [new(HalfLifeSprFrameType.Single, [], [new(-(image.Width >> 1), image.Height >> 1, image.Width, image.Height, pixels)])],
    };
  }

  /// <summary>sprgen's radius: the length of the half-size diagonal, halves rounded down.</summary>
  public static float BoundingRadiusFor(int width, int height)
    => (float)Math.Sqrt((width >> 1) * (width >> 1) + (height >> 1) * (height >> 1));
}
