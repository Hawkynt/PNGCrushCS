using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Minc.Tests;

/// <summary>Volumes this package writes from pictures; nibabel and libminc have read each, and expected.tsv says what they found.</summary>
internal static class MincWrittenFiles {

  public static RawImage Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample, params (string Keyword, string Text)[] texts) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
    Metadata = new() { TextEntries = [.. texts.Select(static t => new TextMetadataEntry(t.Keyword, t.Text))] },
  };

  public static MincFile From(RawImage picture, string extension) => _From<MincFile>(picture, extension);

  private static T _From<T>(RawImage picture, string extension) where T : IImageFromRawImage<T> => T.FromRawImage(picture, extension);

  private static readonly (string, string)[] _place = [
    ("MINC.RealRange", "-1.5 2.25"), ("MINC.Dimensions", "xspace,zspace,yspace"), ("MINC.xspace", "4 -1.5 0.6 0.8 0"), ("MINC.yspace", "-5 2 -0.8 0.6 0"), ("MINC.zspace", "6 3 0 0 1"),
  ];

  private static readonly Dictionary<string, Func<RawImage>> _pictures = new() {
    ["gray8"] = static () => Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7)),
    ["gray16"] = static () => Picture(13, 9, PixelFormat.Gray16, 2, static i => (byte)(i * 11)),
    ["placed"] = static () => Picture(70, 50, PixelFormat.Gray16, 2, static i => (byte)(i * i >> 5), _place),
    ["1x1"] = static () => Picture(1, 1, PixelFormat.Gray8, 1, static _ => 77),
    ["float32"] = static () => Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13)),
    ["gaps8"] = static () => Picture(12, 10, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 2 == 0 ? i * 5 : i % 7 == 0 ? 0 : 255)),
    ["rgb24"] = static () => Picture(7, 5, PixelFormat.Rgb24, 3, static i => (byte)(i * 17)),
    ["rgb48"] = static () => Picture(40, 30, PixelFormat.Rgb48, 6, static i => (byte)(i * 17)),
    ["rgba32"] = static () => Picture(6, 6, PixelFormat.Rgba32, 4, static i => (byte)(i % 4 < 3 ? i * 3 : i % 5 == 0 ? 0 : 200)),
  };

  public static readonly Dictionary<string, Func<MincFile>> All
    = _pictures.SelectMany(static p => new[] { ".mnc", ".mnc2" }.Select(e => (Name: $"written-{p.Key}{e}", Make: (Func<MincFile>)(() => From(p.Value(), e))))).ToDictionary(static p => p.Name, static p => p.Make);
}
