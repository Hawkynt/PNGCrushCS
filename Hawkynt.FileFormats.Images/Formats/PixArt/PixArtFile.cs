using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.FalconScreen;

namespace FileFormat.PixArt;

/// <summary>Atari Falcon PixArt (PIXT), both documented header versions and all RECOIL pixel depths.</summary>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct PixArtFile
  : IImageFormatReader<PixArtFile>, IImageToRawImage<PixArtFile>,
    IImageFromRawImage<PixArtFile>, IImageFormatWriter<PixArtFile>, IImageInfoReader<PixArtFile> {

  private const int _MAX_WIDTH = 65520;
  private const int _MAX_PIXELS = 32_000_000;

  static string IImageFormatMetadata<PixArtFile>.PrimaryExtension => ".pix";
  static string[] IImageFormatMetadata<PixArtFile>.FileExtensions => [".pix"];
  static VideoMode[] IImageFormatMetadata<PixArtFile>.VideoModes => [
    new("RGB", [(new IntegerRange(16, _MAX_WIDTH, 16), new IntegerRange(1, ushort.MaxValue))]),
  ];
  static bool? IImageFormatMetadata<PixArtFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _, out _, out _, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte Version { get; init; }
  public byte Depth { get; init; }
  public byte Layout { get; init; }
  /// <summary>Uninterpreted bytes after the dimension fields.</summary>
  public byte[]? HeaderTail { get; init; }
  public byte[] PaletteData { get; init; }
  public byte[] RasterData { get; init; }

  private static int _HeaderSize(int version) => version == 1 ? 14 : 16;
  private static int _PaletteSize(int depth) => depth is 2 or 4 or 8 ? (1 << depth) * 3 : 0;
  private static bool _TrySize(int width, int height, int depth, int version, int layout, out int raster) {
    raster = 0;
    if (version is not (1 or 2) || width is < 16 or > _MAX_WIDTH || (width & 15) != 0
        || height is < 1 or > ushort.MaxValue || (long)width * height > _MAX_PIXELS
        || depth is not (1 or 2 or 4 or 8 or 16 or 24 or 32)
        || depth != 32 && layout != (depth == 8 ? 0 : 1))
      return false;
    raster = width * height * depth / 8;
    return true;
  }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height, out byte version,
    out byte depth, out byte layout, out int raster) {
    width = height = raster = 0;
    version = depth = layout = 0;
    if (data.Length < 14 || !data.StartsWith("PIXT"u8) || data[4] != 0)
      return false;
    version = data[5];
    layout = data[6];
    depth = data[7];
    width = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
    return data.Length >= _HeaderSize(version) && _TrySize(width, height, depth, version, layout, out raster);
  }

  private static int _DisplayHeight(int width, int height, int depth) => width == 640 && height == 200 && depth == 2 ? 400 : height;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var w, out var h, out _, out var depth, out _, out _)
      ? new ImageInfo(w, _DisplayHeight(w, h, depth), depth, depth <= 8 ? "Indexed" : "RGB", "None") : null;

  public static PixArtFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var width, out var height, out var version, out var depth, out var layout, out var raster))
      throw new InvalidDataException("Invalid PixArt signature, dimensions, version or pixel layout.");
    var header = _HeaderSize(version);
    var palette = _PaletteSize(depth);
    if (data.Length != header + palette + raster)
      throw new InvalidDataException("PixArt raster or palette length disagrees with its header.");
    return new() { Width = width, Height = height, Depth = depth, Version = version, Layout = layout,
      HeaderTail = data[12..header].ToArray(), PaletteData = data.Slice(header, palette).ToArray(),
      RasterData = data[(header + palette)..].ToArray() };
  }

  public static RawImage ToRawImage(PixArtFile file) {
    if (file.Depth == 16)
      return FalconTrueColour.ToRawImage(file.RasterData, file.Width, file.Height);
    if (file.Depth == 24)
      return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgb24, PixelData = file.RasterData[..] };
    if (file.Depth == 32) {
      var rgb = new byte[file.Width * file.Height * 3];
      for (var i = 0; i < file.Width * file.Height; ++i)
        file.RasterData.AsSpan(i * 4 + 1, 3).CopyTo(rgb.AsSpan(i * 3));
      return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgb24, PixelData = rgb };
    }

    var indices = file.Depth == 8 ? file.RasterData[..] : AtariStGraphics.UnpackBitplanes(
      file.RasterData, 0, AtariStGraphics.BytesPerRow(file.Width, file.Depth), file.Depth, file.Width, file.Height);
    var height = _DisplayHeight(file.Width, file.Height, file.Depth);
    if (height != file.Height) {
      var doubled = new byte[file.Width * height];
      for (var y = 0; y < file.Height; ++y) {
        var row = indices.AsSpan(y * file.Width, file.Width);
        row.CopyTo(doubled.AsSpan(y * 2 * file.Width));
        row.CopyTo(doubled.AsSpan((y * 2 + 1) * file.Width));
      }
      indices = doubled;
    }
    return new() { Width = file.Width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = indices, Palette = file.Depth == 1 ? AtariStGraphics.MonochromePalette() : file.PaletteData[..],
      PaletteCount = 1 << file.Depth };
  }

  public static PixArtFile FromRawImage(RawImage image) => FromRawImage(image, 24);

  /// <summary>Authors a native file in the requested storage depth and header version.</summary>
  public static PixArtFile FromRawImage(RawImage image, byte depth, byte version = 2) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > _MAX_WIDTH || image.Height < 1 || !image.HasEnoughPixelData)
      throw new ArgumentException("Invalid PixArt source image.", nameof(image));
    var width = (image.Width + 15) & ~15;
    var layout = (byte)(depth == 8 ? 0 : 1);
    if (!_TrySize(width, image.Height, depth, version, layout, out var size))
      throw new ArgumentException("Unsupported PixArt dimensions, version or depth.", nameof(image));
    if (width != image.Width)
      image = image.SampleTo(width, image.Height);
    byte[] palette = [];
    byte[] raster;
    if (depth <= 8) {
      var indexed = depth == 1 ? image.EnsureIndexed(PixelFormat.Indexed8, AtariStGraphics.MonochromePalette())
        : image.EnsureIndexedAtMost(1 << depth);
      var source = indexed.Palette ?? throw new ArgumentException("An indexed picture needs its palette.", nameof(image));
      palette = new byte[_PaletteSize(depth)];
      if (palette.Length != 0)
        source.AsSpan(0, Math.Min(source.Length, palette.Length)).CopyTo(palette);
      raster = depth == 8 ? indexed.PixelData[..] : AtariStGraphics.PackBitplanes(indexed.PixelData,
        AtariStGraphics.BytesPerRow(width, depth), depth, width, image.Height);
    } else {
      var rgb = image.ToRgb24();
      if (depth == 24)
        raster = rgb[..];
      else if (depth == 16)
        // The shared Falcon encoder quantizes its input in place. Pass an owned copy.
        raster = FalconTrueColour.FromRawImage(new RawImage { Width = width, Height = image.Height,
          Format = PixelFormat.Rgb24, PixelData = rgb[..] }, width, image.Height);
      else {
        raster = new byte[size];
        for (var i = 0; i < width * image.Height; ++i)
          rgb.AsSpan(i * 3, 3).CopyTo(raster.AsSpan(i * 4 + 1));
      }
    }
    return new() { Width = width, Height = image.Height, Depth = depth, Version = version, Layout = layout,
      PaletteData = palette, RasterData = raster };
  }

  public static byte[] ToBytes(PixArtFile file) {
    if (!_TrySize(file.Width, file.Height, file.Depth, file.Version, file.Layout, out var raster)
        || file.PaletteData is null || file.PaletteData.Length != _PaletteSize(file.Depth)
        || file.RasterData is null || file.RasterData.Length != raster)
      throw new ArgumentException("Invalid PixArt layout or raster size.", nameof(file));
    var header = _HeaderSize(file.Version);
    if (file.HeaderTail is { } tail && tail.Length != header - 12)
      throw new ArgumentException("Invalid PixArt header tail.", nameof(file));
    var result = new byte[header + file.PaletteData.Length + raster];
    "PIXT"u8.CopyTo(result);
    result[5] = file.Version; result[6] = file.Layout; result[7] = file.Depth;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(8), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(10), (ushort)file.Height);
    file.HeaderTail?.CopyTo(result, 12);
    file.PaletteData.CopyTo(result, header);
    file.RasterData.CopyTo(result, header + file.PaletteData.Length);
    return result;
  }
}
