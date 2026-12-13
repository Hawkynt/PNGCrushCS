using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ZxUnoRadastan;

/// <summary>ZX-Uno Radastan 128×96 screen with a sixteen-entry G3R3B2 palette.</summary>
/// <remarks>
/// The file is nothing but 6160 bytes, so it makes no claim during content detection: a size-only
/// match outranked the extension of every other headerless format that happens to write 6160 bytes
/// (Apollo HDRU, BFX Bitware, Calamus, Everex fax and compressed Paint Shop among them). It is found
/// through <c>.rad</c> instead, after Radiance has had its turn at that extension.
/// </remarks>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct ZxUnoRadastanFile
  : IImageFormatReader<ZxUnoRadastanFile>, IImageToRawImage<ZxUnoRadastanFile>,
    IImageFromRawImage<ZxUnoRadastanFile>, IImageFormatWriter<ZxUnoRadastanFile>,
    IImageInfoReader<ZxUnoRadastanFile> {
  private const int _NATIVE_WIDTH = 128;
  private const int _NATIVE_HEIGHT = 96;
  private const int _RASTER_SIZE = _NATIVE_WIDTH * _NATIVE_HEIGHT / 2;
  private const int _COLORS = 16;

  static string IImageFormatMetadata<ZxUnoRadastanFile>.PrimaryExtension => ".rad";
  static string[] IImageFormatMetadata<ZxUnoRadastanFile>.FileExtensions => [".rad"];
  static VideoMode[] IImageFormatMetadata<ZxUnoRadastanFile>.VideoModes => [
    new("Radastan", [(_NATIVE_WIDTH * 2, _NATIVE_HEIGHT * 2)], [_COLORS])
  ];

  public int Width => _NATIVE_WIDTH * 2;
  public int Height => _NATIVE_HEIGHT * 2;
  public byte[] PixelData { get; init; }
  public byte[] PaletteCodes { get; init; }

  private static bool _IsScreen(ReadOnlySpan<byte> data)
    => data.Length == _RASTER_SIZE + _COLORS
      && !data.StartsWith("#?RADIANCE"u8) && !data.StartsWith("#?RGBE"u8)
      && !data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
      && !data.StartsWith(new byte[] { 255, 216, 255 }) && !data.StartsWith("BM"u8);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _IsScreen(header) ? new ImageInfo(_NATIVE_WIDTH * 2, _NATIVE_HEIGHT * 2, 4, "Indexed G3R3B2", "None") : null;

  public static ZxUnoRadastanFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_IsScreen(data))
      throw new InvalidDataException("Radastan requires a 6144-byte raster and a 16-byte palette.");
    return new() {
      PixelData = PackedRows.Unpack(data[.._RASTER_SIZE], _NATIVE_WIDTH, _NATIVE_HEIGHT, 4),
      PaletteCodes = data[_RASTER_SIZE..].ToArray(),
    };
  }

  private static byte[] _Palette(ReadOnlySpan<byte> codes) {
    var rgb = new byte[codes.Length * 3];
    for (var i = 0; i < codes.Length; ++i) {
      var code = codes[i];
      rgb[i * 3] = ChannelScaling.Expand3((code >> 2) & 7);
      rgb[i * 3 + 1] = ChannelScaling.Expand3(code >> 5);
      rgb[i * 3 + 2] = ChannelScaling.Expand2(code & 3);
    }
    return rgb;
  }

  public static RawImage ToRawImage(ZxUnoRadastanFile file) {
    var pixels = new byte[_NATIVE_WIDTH * _NATIVE_HEIGHT * 4];
    var width = _NATIVE_WIDTH * 2;
    for (var y = 0; y < _NATIVE_HEIGHT; ++y)
      for (var x = 0; x < _NATIVE_WIDTH; ++x) {
        var index = file.PixelData[y * _NATIVE_WIDTH + x];
        var at = y * 2 * width + x * 2;
        pixels[at] = pixels[at + 1] = pixels[at + width] = pixels[at + width + 1] = index;
      }
    return new() { Width = width, Height = _NATIVE_HEIGHT * 2, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = _Palette(file.PaletteCodes), PaletteCount = _COLORS };
  }

  public static ZxUnoRadastanFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width != _NATIVE_WIDTH || image.Height != _NATIVE_HEIGHT)
      image = image.SampleTo(_NATIVE_WIDTH, _NATIVE_HEIGHT);
    var indexed = image.EnsureIndexedAtMost(_COLORS);
    var codes = new byte[_COLORS];
    for (var i = 0; i < indexed.PaletteCount; ++i) {
      var r = (indexed.Palette![i * 3] * 7 + 127) / 255;
      var g = (indexed.Palette[i * 3 + 1] * 7 + 127) / 255;
      var b = (indexed.Palette[i * 3 + 2] * 3 + 127) / 255;
      codes[i] = (byte)((g << 5) | (r << 2) | b);
    }
    var mapped = image.EnsureIndexed(PixelFormat.Indexed8, _Palette(codes));
    return new() { PixelData = mapped.PixelData[..], PaletteCodes = codes };
  }

  public static byte[] ToBytes(ZxUnoRadastanFile file) {
    if (file.PixelData is not { Length: _NATIVE_WIDTH * _NATIVE_HEIGHT }
        || file.PaletteCodes is not { Length: _COLORS })
      throw new ArgumentException("Radastan requires 128×96 indices and 16 palette bytes.", nameof(file));
    foreach (var index in file.PixelData)
      if (index >= _COLORS)
        throw new ArgumentException("Radastan palette index is outside 0–15.", nameof(file));
    var data = new byte[_RASTER_SIZE + _COLORS];
    PackedRows.Pack(file.PixelData, _NATIVE_WIDTH, _NATIVE_HEIGHT, 4).CopyTo(data, 0);
    file.PaletteCodes.CopyTo(data, _RASTER_SIZE);
    return data;
  }
}
