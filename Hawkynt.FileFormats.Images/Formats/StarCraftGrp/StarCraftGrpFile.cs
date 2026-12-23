using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.StarCraftGrp;

/// <summary>One frame of a GRP: where its box sits on the shared canvas and the palette indices inside it.</summary>
/// <param name="X">Left edge of the box on the canvas.</param>
/// <param name="Y">Top edge of the box on the canvas.</param>
/// <param name="Width">Box width; 0 for a frame with nothing drawn.</param>
/// <param name="Height">Box height.</param>
/// <param name="Pixels">Palette indices of the box, rows from the top; index 0 is transparent.</param>
public sealed record StarCraftGrpFrame(int X, int Y, int Width, int Height, byte[] Pixels);

/// <summary>A StarCraft / Warcraft II GRP sprite sheet: frames on a shared canvas of at most 256x256.</summary>
/// <remarks>
/// A six-byte header — frame count, canvas width and height — then eight bytes a frame: the box's
/// x, y, width and height as bytes and the offset of its data. Compressed data is a table of row
/// offsets and run-length rows; the uncompressed variant, which no flag marks, stores the box's
/// rows back to back. The palette is outside the file. There is no signature, so the format is only
/// chosen by its extension and a structural check; see SPEC.md.
/// </remarks>
public readonly record struct StarCraftGrpFile
  : IImageFormatReader<StarCraftGrpFile>, IImageToRawImage<StarCraftGrpFile>, IImageFromRawImage<StarCraftGrpFile>,
    IImageFormatWriter<StarCraftGrpFile>, IMultiImageFileFormat<StarCraftGrpFile>, IImageInfoReader<StarCraftGrpFile> {

  /// <summary>The most frames the game accepts.</summary>
  public const int MaxFrames = 2400;

  /// <summary>The largest canvas side.</summary>
  public const int MaxSide = 256;

  /// <summary>Bytes of the file header.</summary>
  public const int HeaderSize = 6;

  /// <summary>Bytes of one frame-table entry.</summary>
  public const int FrameEntrySize = 8;

  /// <summary>The extension of a 768-byte palette written beside the sprite.</summary>
  public const string CompanionExtension = ".pal";

  static string IImageFormatMetadata<StarCraftGrpFile>.PrimaryExtension => ".grp";
  static string[] IImageFormatMetadata<StarCraftGrpFile>.FileExtensions => [".grp"];
  static FormatCapability IImageFormatMetadata<StarCraftGrpFile>.Capabilities => FormatCapability.MultiImage;
  static StarCraftGrpFile IImageFormatReader<StarCraftGrpFile>.FromSpan(ReadOnlySpan<byte> data) => StarCraftGrpReader.FromSpan(data);
  static StarCraftGrpFile IImageFormatReader<StarCraftGrpFile>.FromFile(FileInfo file) => StarCraftGrpReader.FromFile(file);
  static byte[] IImageFormatWriter<StarCraftGrpFile>.ToBytes(StarCraftGrpFile file) => StarCraftGrpWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<StarCraftGrpFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, MaxSide), new IntegerRange(1, MaxSide))], [256])
  ];

  /// <summary>Only the whole structure identifies a GRP, so it is never chosen by a header.</summary>
  static bool? IImageFormatMetadata<StarCraftGrpFile>.MatchesSignature(ReadOnlySpan<byte> header) => null;

  /// <summary>Whether every frame and row the file names lies inside it and decodes.</summary>
  static bool? IImageFormatMetadata<StarCraftGrpFile>.MatchesContent(ReadOnlySpan<byte> data) => StarCraftGrpReader.IsValid(data);

  /// <summary>Canvas width shared by every frame.</summary>
  public int Width { get; init; }

  /// <summary>Canvas height shared by every frame.</summary>
  public int Height { get; init; }

  /// <summary>Whether the frames were stored as plain rows rather than run-length rows.</summary>
  public bool Uncompressed { get; init; }

  /// <summary>The frames in file order.</summary>
  public IReadOnlyList<StarCraftGrpFrame> Frames { get; init; }

  /// <summary>256 colours as RGB, or null when no palette was beside the file.</summary>
  public byte[]? Palette { get; init; }

  public static int ImageCount(StarCraftGrpFile file) => file.Frames.Count;

  public static RawImage ToRawImage(StarCraftGrpFile file) => ToRawImage(file, 0);

  /// <summary>One frame on the full canvas, transparent around and inside its box where index 0 is drawn.</summary>
  public static RawImage ToRawImage(StarCraftGrpFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Frames.Count);

    var frame = file.Frames[index];
    var canvas = new byte[file.Width * file.Height];
    for (var y = 0; y < frame.Height; ++y)
      frame.Pixels.AsSpan(y * frame.Width, frame.Width).CopyTo(canvas.AsSpan((frame.Y + y) * file.Width + frame.X));

    var alpha = new byte[256];
    alpha.AsSpan(1).Fill(255);
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = canvas,
      Palette = file.Palette is { Length: 768 } palette ? palette[..] : _GrayRamp(),
      PaletteCount = 256,
      AlphaTable = alpha,
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize)
      return null;

    var frames = header[0] | header[1] << 8;
    var width = header[2] | header[3] << 8;
    var height = header[4] | header[5] << 8;
    return frames is < 1 or > MaxFrames || width is < 1 or > MaxSide || height is < 1 or > MaxSide
      ? null
      : new(width, height, 8, "Indexed8", "RLE", frames);
  }

  /// <summary>A one-frame sheet of the picture, reduced to 255 colours with index 0 left for transparency.</summary>
  /// <remarks>The box is the bounds of what is drawn, as PyMS computes it; pixels less than half opaque are index 0.</remarks>
  public static StarCraftGrpFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > MaxSide || image.Height is < 1 or > MaxSide)
      throw new ArgumentOutOfRangeException(nameof(image), "A GRP canvas is at most 256x256.");

    var count = image.Width * image.Height;
    var bgra = image.ToBgra32();
    var quantized = ColorQuantizer.Quantize(bgra, count, 255);
    var palette = new byte[768];
    quantized.Palette.AsSpan(0, quantized.Count * 3).CopyTo(palette.AsSpan(3));
    var indices = new byte[count];
    for (var i = 0; i < count; ++i)
      indices[i] = bgra[i * 4 + 3] < 128 ? (byte)0 : (byte)(quantized.Indices[i] + 1);

    return new() {
      Width = image.Width,
      Height = image.Height,
      Frames = [StarCraftGrpWriter.Crop(indices, image.Width, image.Height)],
      Palette = palette,
    };
  }

  /// <summary>Writes the palette beside the sprite as the raw 768 bytes StarCraft's <c>.pal</c> files hold.</summary>
  static void IImageFormatWriter<StarCraftGrpFile>.WriteCompanions(StarCraftGrpFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette is { Length: 768 } palette)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, CompanionExtension), palette);
  }

  private static byte[] _GrayRamp() {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i)
      palette[i * 3] = palette[i * 3 + 1] = palette[i * 3 + 2] = (byte)i;

    return palette;
  }
}
