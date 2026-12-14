using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace Crush.Viewer;

/// <summary>Turns a picture upright according to an EXIF orientation value (1 to 8).</summary>
/// <remarks>
/// <para>
/// The eight values are the TIFF 6.0 Orientation tag's: where the stored picture's first row and
/// first column belong. 1 is upright, 3 a half turn, 6 and 8 the two quarter turns a camera held on
/// its side records, and 2, 4, 5 and 7 their mirror images. A camera never turns the pixels itself,
/// so a viewer that ignores the tag shows every portrait photograph lying on its side.
/// </para>
/// <para>
/// A full picture is turned once, when it is decoded, rather than at every paint, and its EXIF
/// block is changed to say it is now upright. Otherwise saving it would write turned pixels under a
/// tag that tells the next viewer to turn them again.
/// </para>
/// </remarks>
internal static class Upright {

  /// <summary>Where the pixel at (x, y) of a w-by-h picture lands, and the size of the result.</summary>
  private static (int X, int Y) _Map(int orientation, int x, int y, int w, int h) => orientation switch {
    2 => (w - 1 - x, y),
    3 => (w - 1 - x, h - 1 - y),
    4 => (x, h - 1 - y),
    5 => (y, x),
    6 => (h - 1 - y, x),
    7 => (h - 1 - y, w - 1 - x),
    8 => (y, w - 1 - x),
    _ => (x, y),
  };

  /// <summary>A thumbnail turned upright.</summary>
  internal static Thumbnail Apply(Thumbnail source, int orientation) {
    if (orientation is <= 1 or > 8)
      return source;

    var (w, h) = (source.Width, source.Height);
    var outputWidth = orientation >= 5 ? h : w;
    var result = new int[w * h];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var (dx, dy) = _Map(orientation, x, y, w, h);
        result[dy * outputWidth + dx] = source.Argb[y * w + x];
      }

    return orientation >= 5 ? new(h, w, result) : new(w, h, result);
  }

  /// <summary>A decoded picture turned upright, with its EXIF orientation reset to say so.</summary>
  internal static RawImage Apply(RawImage source, int orientation) {
    if (orientation is <= 1 or > 8)
      return source;

    var bytesPerPixel = source.Format switch {
      PixelFormat.Rgb24 => 3,
      PixelFormat.Gray8 => 1,
      PixelFormat.Bgra32 or PixelFormat.Rgba32 => 4,
      _ => 0,
    };

    // Anything else is normalised first; the formats a JPEG decodes to are all handled directly.
    var (pixels, format) = bytesPerPixel == 0 ? (source.ToBgra32(), PixelFormat.Bgra32) : (source.PixelData, source.Format);
    if (bytesPerPixel == 0)
      bytesPerPixel = 4;

    var (w, h) = (source.Width, source.Height);
    var outputWidth = orientation >= 5 ? h : w;
    var result = new byte[w * h * bytesPerPixel];
    System.Threading.Tasks.Parallel.For(0, h, y => {
      for (var x = 0; x < w; ++x) {
        var (dx, dy) = _Map(orientation, x, y, w, h);
        Buffer.BlockCopy(pixels, (y * w + x) * bytesPerPixel, result, (dy * outputWidth + dx) * bytesPerPixel, bytesPerPixel);
      }
    });

    return new() {
      Width = outputWidth,
      Height = orientation >= 5 ? w : h,
      Format = format,
      PixelData = result,
      Metadata = _Upright(source.Metadata),
      ColorInfo = source.ColorInfo,
    };
  }

  /// <summary>The metadata with its orientation tag set to 1, so the turned pixels are not turned again.</summary>
  private static ImageMetadata? _Upright(ImageMetadata? metadata) {
    if (metadata?.Exif is not { } exif || exif.Ifd0.Find(ExifData.TagOrientation) == null)
      return metadata;

    var entries = new List<ExifTagEntry>(exif.Ifd0.Entries.Count);
    foreach (var entry in exif.Ifd0.Entries)
      entries.Add(entry.Tag == ExifData.TagOrientation
        ? entry with { RawBytes = exif.LittleEndian ? [1, 0] : [0, 1], Count = 1, Type = ExifTagType.Short }
        : entry);

    return new() {
      Exif = new ExifData {
        LittleEndian = exif.LittleEndian,
        Ifd0 = new() { Entries = entries },
        ExifIfd = exif.ExifIfd,
        GpsIfd = exif.GpsIfd,
      },
      XmpPacket = metadata.XmpPacket,
      Iptc = metadata.Iptc,
      IccProfile = metadata.IccProfile,
      IccProfileName = metadata.IccProfileName,
      DpiX = metadata.DpiX,
      DpiY = metadata.DpiY,
      TextEntries = metadata.TextEntries,
    };
  }
}
