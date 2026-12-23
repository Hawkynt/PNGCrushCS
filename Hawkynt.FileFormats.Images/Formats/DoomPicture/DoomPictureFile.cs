using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DoomPicture;

/// <summary>A Doom picture ("patch"), the column format of id Tech 1 for wall patches, sprites and menu graphics (<c>.lmp</c>).</summary>
/// <remarks>
/// A header of width, height and the two drawing offsets, a 32-bit offset a column, and every
/// column as a list of posts: vertical runs of opaque pixels; what no post covers is transparent.
/// Tall pictures use the DeePsea convention for rows past 254. See SPEC.md.
/// </remarks>
public readonly record struct DoomPictureFile
  : IImageFormatReader<DoomPictureFile>, IImageToRawImage<DoomPictureFile>, IImageFromRawImage<DoomPictureFile>,
    IImageFormatWriter<DoomPictureFile>, IImageInfoReader<DoomPictureFile> {

  /// <summary>Bytes before the column offsets.</summary>
  public const int HeaderSize = 8;

  /// <summary>Doom's fields are signed 16-bit; a larger size is not a picture.</summary>
  public const int MaxDimension = short.MaxValue;

  static string IImageFormatMetadata<DoomPictureFile>.PrimaryExtension => ".lmp";
  static string[] IImageFormatMetadata<DoomPictureFile>.FileExtensions => [".lmp"];
  static DoomPictureFile IImageFormatReader<DoomPictureFile>.FromSpan(ReadOnlySpan<byte> data) => DoomPictureReader.FromSpan(data);
  static DoomPictureFile IImageFormatReader<DoomPictureFile>.FromFile(FileInfo file) => DoomPictureReader.FromFile(file);
  static byte[] IImageFormatWriter<DoomPictureFile>.ToBytes(DoomPictureFile file) => DoomPictureWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<DoomPictureFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, MaxDimension), new IntegerRange(1, MaxDimension))], [256])
  ];

  /// <summary>No signature: only a column table that fits the file and posts that end inside it make a picture.</summary>
  static bool? IImageFormatMetadata<DoomPictureFile>.MatchesContent(ReadOnlySpan<byte> data) => DoomPictureReader.IsValid(data);

  public int Width { get; init; }

  public int Height { get; init; }

  /// <summary>How far left of the thing's or the screen position the picture is drawn.</summary>
  public int LeftOffset { get; init; }

  /// <summary>How far above it the picture is drawn.</summary>
  public int TopOffset { get; init; }

  /// <summary>Palette indices, rows from the top; meaningful where <see cref="Opaque"/> is set.</summary>
  public byte[] Pixels { get; init; }

  /// <summary>Which pixels a post covers.</summary>
  public bool[] Opaque { get; init; }

  /// <summary>256 RGB colours, or null for Doom's own palette.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Indexed through the palette when every pixel is covered, RGBA with transparent gaps otherwise.</summary>
  public static RawImage ToRawImage(DoomPictureFile file) {
    var palette = file.Palette is { Length: >= DoomPlaypal.PaletteSize } own ? own[..DoomPlaypal.PaletteSize] : DoomPlaypal.ToRgb();
    var count = file.Width * file.Height;
    if (Array.IndexOf(file.Opaque, false, 0, count) < 0)
      return new() {
        Width = file.Width,
        Height = file.Height,
        Format = PixelFormat.Indexed8,
        PixelData = file.Pixels[..count],
        Palette = palette,
        PaletteCount = 256,
      };

    var rgba = new byte[count * 4];
    for (var i = 0; i < count; ++i) {
      if (!file.Opaque[i])
        continue;

      var p = file.Pixels[i] * 3;
      rgba[i * 4] = palette[p];
      rgba[i * 4 + 1] = palette[p + 1];
      rgba[i * 4 + 2] = palette[p + 2];
      rgba[i * 4 + 3] = 255;
    }

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize)
      return null;

    var width = DoomPictureReader.ReadInt16(header, 0);
    var height = DoomPictureReader.ReadInt16(header, 2);
    return width < 1 || height < 1 ? null : new(width, height, 8, "Indexed8", "Posts");
  }

  /// <summary>
  /// Maps every pixel to the nearest colour of Doom's palette, so the picture works in the games;
  /// pixels less than half opaque become gaps. The offsets are left at zero.
  /// </summary>
  public static DoomPictureFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > MaxDimension || image.Height is < 1 or > MaxDimension)
      throw new ArgumentOutOfRangeException(nameof(image), $"A Doom picture is 1 to {MaxDimension} pixels each way.");

    var count = image.Width * image.Height;
    var rgba = image.ToRgba32();
    var palette = DoomPlaypal.ToRgb();
    var pixels = new byte[count];
    var opaque = new bool[count];
    var nearest = new Dictionary<int, byte>();
    for (var i = 0; i < count; ++i) {
      if (rgba[i * 4 + 3] < 128)
        continue;

      opaque[i] = true;
      var key = rgba[i * 4] << 16 | rgba[i * 4 + 1] << 8 | rgba[i * 4 + 2];
      if (!nearest.TryGetValue(key, out var index))
        nearest[key] = index = NearestColor(palette, rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);

      pixels[i] = index;
    }

    return new() { Width = image.Width, Height = image.Height, Pixels = pixels, Opaque = opaque };
  }

  /// <summary>The lowest palette index of least squared distance.</summary>
  internal static byte NearestColor(ReadOnlySpan<byte> palette, int r, int g, int b) {
    var best = 0;
    var bestDistance = int.MaxValue;
    for (var i = 0; i < 256; ++i) {
      var dr = palette[i * 3] - r;
      var dg = palette[i * 3 + 1] - g;
      var db = palette[i * 3 + 2] - b;
      var distance = dr * dr + dg * dg + db * db;
      if (distance >= bestDistance)
        continue;

      best = i;
      bestDistance = distance;
      if (distance == 0)
        break;
    }

    return (byte)best;
  }
}
