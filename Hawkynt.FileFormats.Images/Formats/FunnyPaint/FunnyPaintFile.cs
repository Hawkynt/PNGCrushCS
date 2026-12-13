using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.FalconScreen;

namespace FileFormat.FunnyPaint;

/// <summary>Funny Paint for the Atari Falcon, distinct from Commodore 64 Funpaint.</summary>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct FunnyPaintFile
  : IImageFormatReader<FunnyPaintFile>, IImageToRawImage<FunnyPaintFile>,
    IImageFromRawImage<FunnyPaintFile>, IImageFormatWriter<FunnyPaintFile>, IImageInfoReader<FunnyPaintFile> {

  private const int _HEADER = 13;
  private const int _MAX_WIDTH = 65520;
  private const int _MAX_PIXELS = 32_000_000;
  private static ReadOnlySpan<byte> _Magic => [0, 10, 0xCF, 0xE2];

  static string IImageFormatMetadata<FunnyPaintFile>.PrimaryExtension => ".fun";
  static string[] IImageFormatMetadata<FunnyPaintFile>.FileExtensions => [".fun"];
  static VideoMode[] IImageFormatMetadata<FunnyPaintFile>.VideoModes => [
    new("RGB565", [(new IntegerRange(16, _MAX_WIDTH, 16), new IntegerRange(1, ushort.MaxValue))]),
  ];
  static bool? IImageFormatMetadata<FunnyPaintFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte Depth { get; init; }
  public byte[]? HeaderTail { get; init; }
  public byte[] RasterData { get; init; }
  /// <summary>The 12-byte post-raster block for indexed files or trailing data for RGB565 files.</summary>
  public byte[]? PostRaster { get; init; }
  /// <summary>Original VDI palette bytes; empty in RGB565 mode.</summary>
  public byte[] PaletteData { get; init; }

  private static int _PaletteSize(int depth) => depth == 16 ? 0 : (1 << depth) * 6;
  private static bool _TrySize(int width, int height, int depth, out int raster) {
    raster = 0;
    if (width is < 16 or > _MAX_WIDTH || (width & 15) != 0 || height is < 1 or > ushort.MaxValue
        || (long)width * height > _MAX_PIXELS || depth is not (1 or 2 or 4 or 8 or 16))
      return false;
    raster = width * height * depth / 8;
    return true;
  }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height, out byte depth, out int raster) {
    width = height = raster = 0;
    depth = 0;
    if (data.Length < _HEADER || !data.StartsWith(_Magic) || data[8] != 0)
      return false;
    width = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
    depth = data[9];
    return _TrySize(width, height, depth, out raster);
  }

  private static int _ScaleX(int width, int height, int depth) => width == 320 && height == 480 && depth == 8 ? 2 : 1;
  private static int _ScaleY(int width, int height, int depth) => width == 640 && height == 200 && depth == 2 ? 2 : 1;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var w, out var h, out var depth, out _)
      ? new ImageInfo(w * _ScaleX(w, h, depth), h * _ScaleY(w, h, depth), depth, depth == 16 ? "RGB565" : "Indexed", "None") : null;

  public static FunnyPaintFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var width, out var height, out var depth, out var raster))
      throw new InvalidDataException("Invalid Funny Paint signature, dimensions or depth.");
    var end = _HEADER + raster;
    var palSize = _PaletteSize(depth);
    if (data.Length < end || (depth != 16 && data.Length != end + 12 + palSize))
      throw new InvalidDataException("Funny Paint raster or palette length disagrees with its header.");
    return new() { Width = width, Height = height, Depth = depth, HeaderTail = data[10.._HEADER].ToArray(),
      RasterData = data[_HEADER..end].ToArray(), PostRaster = depth == 16 ? data[end..].ToArray() : data.Slice(end, 12).ToArray(),
      PaletteData = depth == 16 ? [] : data[(end + 12)..].ToArray() };
  }

  public static RawImage ToRawImage(FunnyPaintFile file) {
    if (file.Depth == 16)
      return FalconTrueColour.ToRawImage(file.RasterData, file.Width, file.Height);
    var indices = AtariStGraphics.UnpackBitplanes(file.RasterData, 0,
      AtariStGraphics.BytesPerRow(file.Width, file.Depth), file.Depth, file.Width, file.Height);
    var colors = 1 << file.Depth;
    var palette = file.Depth == 1 ? AtariStGraphics.MonochromePalette()
      : AtariStGraphics.ReadVdiPalette(file.PaletteData, 0, colors, file.Depth);
    var sx = _ScaleX(file.Width, file.Height, file.Depth);
    var sy = _ScaleY(file.Width, file.Height, file.Depth);
    var w = file.Width * sx;
    var h = file.Height * sy;
    if (sx != 1 || sy != 1) {
      var scaled = new byte[w * h];
      for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x)
        scaled[y * w + x] = indices[y / sy * file.Width + x / sx];
      indices = scaled;
    }
    return new() { Width = w, Height = h, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = colors };
  }

  public static FunnyPaintFile FromRawImage(RawImage image) => FromRawImage(image, 16);

  /// <summary>Authors a native raster in the requested planar or true-colour mode.</summary>
  public static FunnyPaintFile FromRawImage(RawImage image, byte depth) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > _MAX_WIDTH || image.Height < 1 || !image.HasEnoughPixelData)
      throw new ArgumentException("Invalid Funny Paint source image.", nameof(image));
    var width = (image.Width + 15) & ~15;
    if (!_TrySize(width, image.Height, depth, out _))
      throw new ArgumentException("Unsupported Funny Paint dimensions or depth.", nameof(image));
    if (width != image.Width)
      image = image.SampleTo(width, image.Height);
    if (depth == 16) {
      // The shared true-colour encoder quantizes in place. Do not mutate caller-owned storage.
      var rgb = new RawImage { Width = width, Height = image.Height, Format = PixelFormat.Rgb24, PixelData = image.ToRgb24()[..] };
      return new() { Width = width, Height = image.Height, Depth = depth,
        RasterData = FalconTrueColour.FromRawImage(rgb, width, image.Height), PaletteData = [] };
    }

    var colors = 1 << depth;
    var indexed = depth == 1 ? image.EnsureIndexed(PixelFormat.Indexed8, AtariStGraphics.MonochromePalette())
      : image.EnsureIndexedAtMost(colors);
    var palette = new byte[colors * 6];
    // Choose the least VDI thousandth that reads back to the original 8-bit component.
    // The existing VDI permutation is shared; rounding down on both sides would lose a level.
    for (var i = 0; i < colors; ++i) {
      var source = AtariStGraphics.VdiToHardwareIndex(i, depth) * 3;
      for (var c = 0; c < 3; ++c) {
        var value = source + c < indexed.Palette!.Length ? indexed.Palette[source + c] : 0;
        BinaryPrimitives.WriteUInt16BigEndian(palette.AsSpan(i * 6 + c * 2), (ushort)((value * 1000 + 254) / 255));
      }
    }
    return new() { Width = width, Height = image.Height, Depth = depth, PaletteData = palette,
      PostRaster = new byte[12], RasterData = AtariStGraphics.PackBitplanes(indexed.PixelData,
        AtariStGraphics.BytesPerRow(width, depth), depth, width, image.Height) };
  }

  public static byte[] ToBytes(FunnyPaintFile file) {
    if (!_TrySize(file.Width, file.Height, file.Depth, out var raster)
        || file.RasterData is null || file.RasterData.Length != raster
        || file.PaletteData is null || file.PaletteData.Length != _PaletteSize(file.Depth)
        || file.HeaderTail is { Length: not 3 } || (file.Depth != 16 && file.PostRaster is not { Length: 12 }))
      throw new ArgumentException("Invalid Funny Paint layout or raster length.", nameof(file));
    var post = file.PostRaster ?? [];
    var result = new byte[checked(_HEADER + raster + post.Length + file.PaletteData.Length)];
    _Magic.CopyTo(result);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6), (ushort)file.Height);
    result[9] = file.Depth;
    file.HeaderTail?.CopyTo(result, 10);
    file.RasterData.CopyTo(result, _HEADER);
    post.CopyTo(result, _HEADER + raster);
    file.PaletteData.CopyTo(result, _HEADER + raster + post.Length);
    return result;
  }
}
