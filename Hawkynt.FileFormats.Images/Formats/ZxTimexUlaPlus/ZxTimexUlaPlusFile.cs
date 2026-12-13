using System;
using System.IO;
using FileFormat.Core;
using FileFormat.ZxUlaPlus;

namespace FileFormat.ZxTimexUlaPlus;

/// <summary>Timex hi-colour screen with one ULAplus attribute per eight-pixel strip.</summary>
/// <remarks>
/// The file is 12352 bytes and nothing else, so it makes no claim during content detection: a
/// size-only match outranked the extension of any other format that happens to write 12352 bytes
/// (TIM2 and VIPS among them). <c>.tcu</c> and <c>.scr</c> reach it through the extension instead.
/// </remarks>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct ZxTimexUlaPlusFile
  : IImageFormatReader<ZxTimexUlaPlusFile>, IImageToRawImage<ZxTimexUlaPlusFile>,
    IImageFromRawImage<ZxTimexUlaPlusFile>, IImageFormatWriter<ZxTimexUlaPlusFile>,
    IImageInfoReader<ZxTimexUlaPlusFile> {

  private const int _WIDTH = ZxSpectrumGraphics.ScreenWidth;
  private const int _HEIGHT = ZxSpectrumGraphics.ScreenHeight;
  private const int _PLANE = ZxSpectrumGraphics.BitmapSize;
  private const int _PALETTE = 64;
  private const int _SIZE = _PLANE * 2 + _PALETTE;

  static string IImageFormatMetadata<ZxTimexUlaPlusFile>.PrimaryExtension => ".tcu";
  static string[] IImageFormatMetadata<ZxTimexUlaPlusFile>.FileExtensions => [".tcu", ".scr"];
  static VideoMode[] IImageFormatMetadata<ZxTimexUlaPlusFile>.VideoModes => [new("Timex ULAplus", [(_WIDTH, _HEIGHT)], [64])];

  public int Width => _WIDTH;
  public int Height => _HEIGHT;
  /// <summary>Both planes are in native Spectrum memory order.</summary>
  public byte[] BitmapData { get; init; }
  public byte[] AttributeData { get; init; }
  public byte[] PaletteData { get; init; }

  private static bool _IsScreen(ReadOnlySpan<byte> data)
    => data.Length == _SIZE && !data.StartsWith("BM"u8)
      && !data.StartsWith(new byte[] { 137,80,78,71,13,10,26,10 })
      && !data.StartsWith(new byte[] { 255,216,255 }) && !data.StartsWith("GIF8"u8);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _IsScreen(header) ? new ImageInfo(_WIDTH, _HEIGHT, 1, "ULAplus 64-color palette", "None") : null;

  public static ZxTimexUlaPlusFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_IsScreen(data))
      throw new InvalidDataException("Timex ULAplus requires two 6144-byte planes and 64 palette bytes.");
    return new() { BitmapData = data[.._PLANE].ToArray(), AttributeData = data[_PLANE..(_PLANE * 2)].ToArray(),
      PaletteData = data[(_PLANE * 2)..].ToArray() };
  }

  private static byte[] _PaletteRgb(ReadOnlySpan<byte> codes) {
    var result = new byte[codes.Length * 3];
    for (var i = 0; i < codes.Length; ++i) {
      var color = ZxUlaPlusFile.DecodePaletteEntry(codes[i]);
      result[i * 3] = (byte)(color >> 16);
      result[i * 3 + 1] = (byte)(color >> 8);
      result[i * 3 + 2] = (byte)color;
    }
    return result;
  }

  private static byte _Code(ReadOnlySpan<byte> rgb)
    => (byte)(((rgb[1] * 7 + 127) / 255 << 5) | ((rgb[0] * 7 + 127) / 255 << 2) | ((rgb[2] * 3 + 127) / 255));

  public static RawImage ToRawImage(ZxTimexUlaPlusFile file) {
    var pixels = new byte[_WIDTH * _HEIGHT];
    for (var y = 0; y < _HEIGHT; ++y)
    for (var col = 0; col < _WIDTH / 8; ++col) {
      var at = ZxSpectrumGraphics.LineOffset(y) + col;
      var attribute = file.AttributeData[at];
      var group = (attribute >> 6) * 16;
      var ink = group + (attribute & 7);
      var paper = group + 8 + ((attribute >> 3) & 7);
      for (var x = 0; x < 8; ++x)
        pixels[y * _WIDTH + col * 8 + x] = (byte)((file.BitmapData[at] & (128 >> x)) != 0 ? ink : paper);
    }
    return new() { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8, PixelData = pixels,
      Palette = _PaletteRgb(file.PaletteData), PaletteCount = _PALETTE };
  }

  private static bool _TryNativePalette(RawImage image, out ZxTimexUlaPlusFile file) {
    file = default;
    if (image.Format != PixelFormat.Indexed8 || image.PaletteCount != _PALETTE
        || image.Palette is not { Length: _PALETTE * 3 } palette || image.HasAlpha
        || image.PixelData.Length != _WIDTH * _HEIGHT)
      return false;
    var codes = new byte[_PALETTE];
    for (var i = 0; i < codes.Length; ++i)
      codes[i] = _Code(palette.AsSpan(i * 3, 3));
    if (!_PaletteRgb(codes).AsSpan().SequenceEqual(palette))
      return false;
    var bitmap = new byte[_PLANE];
    var attributes = new byte[_PLANE];
    for (var y = 0; y < _HEIGHT; ++y)
    for (var col = 0; col < _WIDTH / 8; ++col) {
      var strip = image.PixelData.AsSpan(y * _WIDTH + col * 8, 8);
      if (strip[0] >= _PALETTE)
        return false;
      var group = strip[0] >> 4;
      var ink = -1;
      var paper = -1;
      var bits = 0;
      for (var x = 0; x < strip.Length; ++x) {
        var index = strip[x];
        if ((index >> 4) != group)
          return false;
        if ((index & 8) == 0) {
          if (ink >= 0 && ink != (index & 7))
            return false;
          ink = index & 7;
          bits |= 128 >> x;
        } else {
          if (paper >= 0 && paper != (index & 7))
            return false;
          paper = index & 7;
        }
      }
      var at = ZxSpectrumGraphics.LineOffset(y) + col;
      bitmap[at] = (byte)bits;
      attributes[at] = (byte)((group << 6) | (Math.Max(paper, 0) << 3) | Math.Max(ink, 0));
    }
    file = new() { BitmapData = bitmap, AttributeData = attributes, PaletteData = codes };
    return true;
  }

  public static ZxTimexUlaPlusFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width != _WIDTH || image.Height != _HEIGHT)
      image = image.SampleTo(_WIDTH, _HEIGHT);
    if (_TryNativePalette(image, out var native))
      return native;
    var rgb = image.ToRgb24();
    var indexed = image.EnsureIndexedAtMost(8);
    var codes = new byte[_PALETTE];
    for (var i = 0; i < 8; ++i) {
      var code = i < indexed.PaletteCount ? _Code(indexed.Palette!.AsSpan(i * 3, 3)) : (byte)0;
      for (var group = 0; group < 8; ++group)
        codes[group * 8 + i] = code;
    }
    var colors = _PaletteRgb(codes.AsSpan(0, 8));
    var bitmap = new byte[_PLANE];
    var attrs = new byte[_PLANE];
    Span<int> distances = stackalloc int[64];
    for (var y = 0; y < _HEIGHT; ++y)
    for (var col = 0; col < _WIDTH / 8; ++col) {
      for (var x = 0; x < 8; ++x)
      for (var color = 0; color < 8; ++color) {
        var at = (y * _WIDTH + col * 8 + x) * 3;
        var dr = rgb[at] - colors[color * 3];
        var dg = rgb[at + 1] - colors[color * 3 + 1];
        var db = rgb[at + 2] - colors[color * 3 + 2];
        distances[x * 8 + color] = 77 * dr * dr + 150 * dg * dg + 29 * db * db;
      }
      var best = int.MaxValue;
      var bestAttr = 0;
      var bestBits = 0;
      for (var ink = 0; ink < 8; ++ink)
      for (var paper = 0; paper < 8; ++paper) {
        var cost = 0;
        var bits = 0;
        for (var x = 0; x < 8; ++x) {
          var a = distances[x * 8 + ink];
          var b = distances[x * 8 + paper];
          cost += Math.Min(a, b);
          if (a <= b) bits |= 128 >> x;
        }
        if (cost >= best) continue;
        best = cost; bestAttr = (paper << 3) | ink; bestBits = bits;
      }
      var target = ZxSpectrumGraphics.LineOffset(y) + col;
      attrs[target] = (byte)bestAttr;
      bitmap[target] = (byte)bestBits;
    }
    return new() { BitmapData = bitmap, AttributeData = attrs, PaletteData = codes };
  }

  public static byte[] ToBytes(ZxTimexUlaPlusFile file) {
    if (file.BitmapData is not { Length: _PLANE } || file.AttributeData is not { Length: _PLANE }
        || file.PaletteData is not { Length: _PALETTE })
      throw new ArgumentException("Invalid Timex ULAplus plane or palette length.", nameof(file));
    return [..file.BitmapData, ..file.AttributeData, ..file.PaletteData];
  }
}
